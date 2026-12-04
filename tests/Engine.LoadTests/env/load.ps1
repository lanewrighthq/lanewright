#Requires -Version 7.0
<#
.SYNOPSIS
    The environment and the database lifecycle of the load test (Plan 5). Thin: the logic lives in the Engine.LoadTests tool.

.DESCRIPTION
    The local PostgreSQL service of this machine (T10: 127.0.0.1:5432, the owner's server, shared with other databases). The script
    creates, clones and drops only databases named engine_load_*; nothing else on that server is created, changed or dropped, and it
    never changes a server setting. The settings of D3 are applied by the owner (a configuration change and a service restart); the script checks
    them before a seed, a clone, a node and a run. The password comes from the user's pgpass file and never passes through here.
    The signing key of the load host is made once into artifacts/load/.env (git-ignored) and reaches the tool only as an environment
    variable of its own process; nothing here prints it.
    Two exceptions to "nothing else is changed", both the operator's own: "psql <database> <sql>" runs the SQL it is given as the
    server's superuser (only the database name is checked), and a seed's CHECKPOINT and a clone (createdb --strategy=file_copy) make the
    server write a checkpoint, which is work on the shared server, not a change of it.

    load.ps1 status | footprint
    load.ps1 createdb <name> | dropdb <name> [-Force] | clone <template> <name>
    load.ps1 seed <profile> [variant] [--Key=Value ...]   seeds engine_load_seed_<profile>[_<variant>] (created with createdb first), then freezes it
    load.ps1 host <api|worker|api,worker> <database> [--Key=Value ...]
    load.ps1 run <scenario> <database> [--Key=Value ...]   drives the nodes that are running; writes artifacts/load/<run id>/
    load.ps1 args [--Key=Value ...]                        prints the arguments the tool would get (how PowerShell split them, joined again)
    load.ps1 outage ...                                    refused on the local server (see $OutageRefusal)
    load.ps1 psql <database> [sql]                         the operator's own SQL, as the superuser: nothing checks it
    load.ps1 token <tenant> <user> <roles> [groups]
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)] [string] $Command = 'help',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)] [string[]] $Arguments = @(),
    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

# ---- Settings: the only place these are typed -------------------------------------------------------------------------------

# The disk the load environment may take, in GB (T4). Checked before every seed and every clone.
$DiskBudgetGb = 80
# What a seeded instance takes on disk, history included, in bytes: the 1 % seed of 2026-12-02 measured 6,755 (G2), rounded up.
$BytesPerInstanceEstimate = 7000
# The large-state share of that seed (the profile's). A seed with a larger share plans the difference with the next setting.
$BytesPerInstanceLargeShare = 0.10
# What a large state adds to an instance, in bytes: an estimate, not measured. The large payload is 5,120 bytes over the normal one and
# does not compress; three stored copies (the state, its history, the dead outbox row) are assumed. Replace it once a seed with
# --Load:LargeShare=1 is measured.
$BytesPerLargeStateEstimate = 16000
# What one 30-minute run adds to its database, in GB (2^30): history, summaries and dead rows, 16.4 in the Task 1 report, rounded up.
# Every run database is counted with it, so two of them at once are refused (T4). Replace it by the measured value after Task 3.
$RunGrowthGb = 17
# The server (T10): this machine's PostgreSQL service. Loopback only; the user's pgpass file holds the password.
$PgHost = '127.0.0.1'
$PgPort = 5432
$PgUser = 'postgres'
# The database the client programs connect to when they ask about the server or create and drop a load database.
$MaintenanceDatabase = 'postgres'
$PgBinDirectory = 'C:\Program Files\PostgreSQL\18\bin'
# What a result records as the server (EnvironmentInfo.Server); Validity knows this value (a test compares the two).
$ServerKind = 'local-service'
# What status shows besides $ServerSettings; with them, the settings a result records (StatSql.ReportedSettings, a test compares).
$StatusOnlySettings = @('server_version', 'data_checksums', 'io_method', 'wal_compression', 'default_toast_compression')
# The settings of D3 a load run needs, as SHOW prints them. The owner applies them; the script only checks them.
# fsync, synchronous_commit and full_page_writes are on, always (K108): a number measured with them off is a false number.
$ServerSettings = [ordered]@{
    'shared_preload_libraries' = 'pg_stat_statements'
    'pg_stat_statements.max'   = '5000'
    'pg_stat_statements.track' = 'top'
    'track_io_timing'          = 'on'
    'track_wal_io_timing'      = 'on'
    'max_connections'          = '200'
    'shared_buffers'           = '4GB'
    'effective_cache_size'     = '12GB'
    'max_wal_size'             = '16GB'
    'min_wal_size'             = '2GB'
    'fsync'                    = 'on'
    'synchronous_commit'       = 'on'
    'full_page_writes'         = 'on'
}
$HostApiPort = 5080
$HostWorkerPort = 5081
# The outage scenario stopped the dedicated container. Here the server is the owner's Windows service: stopping it needs an
# administrator and takes the owner's other databases down with it.
$OutageRefusal = 'The outage scenario is not runnable on the local server: it would stop the PostgreSQL Windows service, which needs an administrator and stops the owner''s other databases. It needs a dedicated server.'
$CloneAttempts = 5
$CloneRetrySeconds = 3

# The guard of the tool (DatabaseGuard) checks the same rules; a test compares the two.
$DatabaseNamePattern = '^engine_load_[a-z0-9_]{1,40}\z'
$DatabasePrefix = 'engine_load_'
$TemplatePrefix = 'engine_load_seed_'

$ToolDirectory = Split-Path -Parent $PSScriptRoot
$RepoRoot = (Resolve-Path (Join-Path $ToolDirectory '../..')).Path
$ArtifactsDirectory = Join-Path $RepoRoot 'artifacts/load'
$EnvFile = Join-Path $ArtifactsDirectory '.env'
$ToolProject = Join-Path $ToolDirectory 'Engine.LoadTests.csproj'
$ToolOutputDirectory = Join-Path $ToolDirectory 'bin/Release/net10.0'
$Psql = Join-Path $PgBinDirectory 'psql.exe'
$CreateDb = Join-Path $PgBinDirectory 'createdb.exe'
$DropDb = Join-Path $PgBinDirectory 'dropdb.exe'
$PgIsReady = Join-Path $PgBinDirectory 'pg_isready.exe'
# The connection arguments of every client program: -w never asks for a password (it comes from pgpass or the call fails).
$PgConnection = @('-h', $PgHost, '-p', "$PgPort", '-U', $PgUser, '-w')
$ToolBuilt = $false

# PowerShell splits an argument that starts with a dash at its first colon: "--Load:Key=Value" arrives as "--Load" and "Key=Value",
# and "--urls=http://127.0.0.1:5080" as "--urls=http" and "//127.0.0.1:5080".
# This puts the two parts back together, so that every setting reaches the tool as one --Section:Key=Value argument.
function Join-ToolArguments([string[]] $Items) {
    $joined = @()
    $index = 0
    while ($index -lt $Items.Count) {
        if ($Items[$index] -cmatch '^--[A-Za-z][^:]*$' -and $index + 1 -lt $Items.Count -and $Items[$index + 1] -cnotmatch '^--') {
            $joined += "$($Items[$index]):$($Items[$index + 1])"
            $index += 2
        }
        else {
            $joined += $Items[$index]
            $index++
        }
    }
    return $joined
}

# The settings a verb passes on to the tool: the parts PowerShell split joined again, nothing empty. Always an array, so that no
# empty argument reaches the tool when there is none (an empty result of a function is $null, and @(...) + $null adds one).
function ConvertTo-ToolArguments([string[]] $Items) {
    return , @(Join-ToolArguments @($Items | Where-Object { $_ }))
}

function Get-Commit {
    return (git -C $RepoRoot rev-parse --short HEAD)
}

# ---- Checks -----------------------------------------------------------------------------------------------------------------

# The server is this machine's, reached on loopback only.
function Assert-Settings {
    if ($PgHost -cnotin @('127.0.0.1', 'localhost', '::1') -or $PgPort -lt 1 -or $PgPort -gt 65535) {
        throw "Refusing ${PgHost}:${PgPort}: the load server is this machine's, on a loopback address."
    }
}

function Assert-LoadName([string] $Name) {
    if ($Name -cnotmatch $DatabaseNamePattern) {
        throw "A load database name matches $DatabaseNamePattern."
    }
}

function Assert-Running {
    & $PgIsReady -h $PgHost -p "$PgPort" -q
    if ($LASTEXITCODE -ne 0) {
        throw "The PostgreSQL server on ${PgHost}:${PgPort} does not answer."
    }
}

# Every setting of D3 is in effect: a seed or a run on other settings would measure another server.
function Assert-ServerSettings {
    Assert-Running
    $differences = @()
    foreach ($name in $ServerSettings.Keys) {
        $actual = Invoke-Sql $MaintenanceDatabase "SHOW $name"
        if ($actual -cne $ServerSettings[$name]) { $differences += "$name is '$actual', the load test needs '$($ServerSettings[$name])'" }
    }
    if ($differences.Count -gt 0) {
        throw "The server is not set up for the load test (the owner applies the settings and restarts the service): $($differences -join '; ')."
    }
}

function Assert-ProfileName([string] $Profile) {
    $file = Join-Path $ToolDirectory "Profiles/$Profile.json"
    if ($Profile -cnotmatch '^[a-z0-9]+$' -or -not (Test-Path $file)) {
        throw "There is no load profile '$Profile' (see tests/Engine.LoadTests/Profiles)."
    }
    return $file
}

# ---- Environment and secrets ------------------------------------------------------------------------------------------------

function Initialize-Env {
    if (Test-Path $EnvFile) { return }
    New-Item -ItemType Directory -Force $ArtifactsDirectory | Out-Null
    $signing = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Set-Content -Path $EnvFile -Value @("Load__SigningKey=$signing") -Encoding ascii
    Write-Host "Made $EnvFile (git-ignored)."
}

function Read-Env {
    Initialize-Env
    $values = @{}
    foreach ($line in Get-Content $EnvFile) {
        $name, $value = $line -split '=', 2
        $values[$name] = $value
    }
    return $values
}

# ---- The server -------------------------------------------------------------------------------------------------------------

# Runs one statement with psql and returns the output lines. Every name in $Sql is a checked load name or a constant.
function Invoke-Sql([string] $Database, [string] $Sql) {
    $output = & $Psql @PgConnection -d $Database -X -q -At -v ON_ERROR_STOP=1 -c $Sql
    if ($LASTEXITCODE -ne 0) { throw "psql failed on $Database." }
    return $output
}

function Get-DatabaseBytes([string] $Database) {
    return [long] (Invoke-Sql $MaintenanceDatabase "SELECT pg_database_size('$Database')")
}

function Test-Database([string] $Database) {
    return (Invoke-Sql $MaintenanceDatabase "SELECT count(*) FROM pg_database WHERE datname = '$Database'") -eq '1'
}

function Set-AllowConnections([string] $Database, [bool] $Allow) {
    $flag = if ($Allow) { 'true' } else { 'false' }
    Invoke-Sql $MaintenanceDatabase "ALTER DATABASE `"$Database`" WITH ALLOW_CONNECTIONS $flag" | Out-Null
}

# Drops a load database; the name was checked by the caller.
function Remove-LoadDatabase([string] $Name) {
    & $DropDb @PgConnection --if-exists $Name
    if ($LASTEXITCODE -ne 0) { throw "dropdb $Name failed." }
}

# ---- The tool ---------------------------------------------------------------------------------------------------------------

function Build-Tool {
    if ($script:ToolBuilt) { return }
    dotnet build $ToolProject -c Release -nologo -v quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The load tool did not build.' }
    $script:ToolBuilt = $true
}

# Runs a verb of the tool. The database and the signing key reach it as environment variables of its own process only; Npgsql
# reads the password from the user's pgpass file, as psql does. A verb with a database gets the key as well; -SigningKey gives it
# without one. The tool's output goes to the console and the exit code is returned, or, with -Output, the output is the caller's
# (a token) and the exit code is in $LASTEXITCODE.
function Invoke-Tool([string] $Database, [string[]] $ToolArguments, [switch] $SigningKey, [switch] $Output) {
    Build-Tool
    $dll = Join-Path $ToolOutputDirectory 'Engine.LoadTests.dll'
    $names = @()
    if ($Database) {
        $env:Engine__ConnectionString = "Host=$PgHost;Port=$PgPort;Database=$Database;Username=$PgUser"
        $names += 'Engine__ConnectionString'
    }
    if ($Database -or $SigningKey) {
        $env:Load__SigningKey = (Read-Env)['Load__SigningKey']
        $names += 'Load__SigningKey'
    }
    try {
        if ($Output) {
            & dotnet $dll @ToolArguments
        }
        else {
            & dotnet $dll @ToolArguments | Out-Host
            return $LASTEXITCODE
        }
    }
    finally {
        foreach ($name in $names) { Remove-Item "Env:$name" -ErrorAction Ignore }
    }
}

# ---- The disk budget (T4) ---------------------------------------------------------------------------------------------------

function Get-DirectoryBytes([string] $Path) {
    if (-not (Test-Path $Path)) { return 0 }
    $sum = (Get-ChildItem $Path -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum
    return [long] ($(if ($null -eq $sum) { 0 } else { $sum }))
}

# The load databases on the server: templates and run databases. The owner's other databases are not the budget's.
function Get-LoadDatabasesBytes {
    return [long] (Invoke-Sql $MaintenanceDatabase "SELECT COALESCE(sum(pg_database_size(datname)), 0) FROM pg_database WHERE datname LIKE '$($DatabasePrefix)%'")
}

# The write-ahead log on disk now. The server's, so the owner's databases write into it as well: counting all of it is the safe side.
function Get-WalBytes {
    return [long] (Invoke-Sql $MaintenanceDatabase 'SELECT COALESCE(sum(size), 0) FROM pg_ls_waldir()')
}

# The most the log may take: the server's own max_wal_size, in bytes.
function Get-WalCapBytes {
    return [long] (Invoke-Sql $MaintenanceDatabase "SELECT setting::bigint * 1024 * 1024 FROM pg_settings WHERE name = 'max_wal_size'")
}

# The free space of the drive that holds the server's data directory: what the budget allows must also be there.
function Get-DataDriveFreeBytes {
    $directory = Invoke-Sql $MaintenanceDatabase 'SHOW data_directory'
    return [long] ([System.IO.DriveInfo]::new([System.IO.Path]::GetPathRoot($directory)).AvailableFreeSpace)
}

# The databases a run starts on (clones), not the seeded templates: each is still to grow by one run.
function Get-RunDatabaseCount {
    $pattern = '^' + $DatabasePrefix
    return [long] (Invoke-Sql $MaintenanceDatabase "SELECT count(*) FROM pg_database WHERE datname ~ '$pattern' AND datname !~ '^$TemplatePrefix'")
}

function Get-UsedBytes {
    return (Get-LoadDatabasesBytes) + (Get-WalBytes) + (Get-DirectoryBytes $ArtifactsDirectory)
}

# Asks the tool (the verb "budget check", or "budget seed") whether what is on disk now, plus what the step adds, plus the growth the
# run databases still have in front of them, plus the log up to its cap, stays inside the budget and inside the free space of the data
# drive. $Step is the sub-verb with what the step adds: check --Budget:AddedBytes=..., or seed with the seed's own arguments.
function Assert-DiskBudget([string[]] $Step, [long] $RunDatabasesAfter) {
    $code = Invoke-Tool $null (@('budget') + $Step + @(
        "--Budget:UsedBytes=$(Get-UsedBytes)",
        "--Budget:RunDatabasesAfter=$RunDatabasesAfter",
        "--Budget:RunGrowthBytes=$($RunGrowthGb * 1GB)",
        "--Budget:WalBytes=$(Get-WalBytes)",
        "--Budget:WalCapBytes=$(Get-WalCapBytes)",
        "--Budget:FreeBytes=$(Get-DataDriveFreeBytes)",
        "--Budget:LimitGb=$DiskBudgetGb"))
    if ($code -ne 0) { throw "Stopped by the disk budget of $DiskBudgetGb GB or the free space of the data drive; see the line above." }
}

# ---- Commands ---------------------------------------------------------------------------------------------------------------

function Invoke-Status {
    Assert-Running
    foreach ($setting in @($StatusOnlySettings) + @($ServerSettings.Keys)) {
        Write-Host ('{0,-28} {1}' -f $setting, (Invoke-Sql $MaintenanceDatabase "SHOW $setting"))
    }
    Write-Host ('{0,-28} {1}:{2}' -f 'server (loopback only)', $PgHost, $PgPort)
    Assert-ServerSettings
    Write-Host 'Every setting of D3 is in effect.'
}

function Invoke-CreateDb([string] $Name) {
    Assert-LoadName $Name
    Assert-Running
    if (Test-Database $Name) { throw "The database $Name exists." }
    & $CreateDb @PgConnection $Name
    if ($LASTEXITCODE -ne 0) { throw "createdb $Name failed." }
    # The extension is per database; a template that has it gives it to every clone (T5). Without it the database is useless
    # and would be reported as existing: drop it again, and fail.
    try {
        Invoke-Sql $Name 'CREATE EXTENSION IF NOT EXISTS pg_stat_statements' | Out-Null
    }
    catch {
        Remove-LoadDatabase $Name
        throw "pg_stat_statements could not be installed in $Name; the database was dropped."
    }
    Write-Host "Created $Name with pg_stat_statements."
}

function Invoke-DropDb([string] $Name) {
    Assert-LoadName $Name
    Assert-Running
    if ($Name.StartsWith($TemplatePrefix, [StringComparison]::Ordinal) -and -not $Force) {
        throw "$Name is a seeded template (hours of work): drop it with -Force."
    }
    Remove-LoadDatabase $Name
    $info = Join-Path $ArtifactsDirectory "datasets/$Name.json"
    if (Test-Path $info) { Remove-Item $info }
    Write-Host "Dropped $Name."
}

function Invoke-Clone([string] $Template, [string] $Name) {
    Assert-LoadName $Template
    Assert-LoadName $Name
    Assert-ServerSettings
    if (-not $Template.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "A clone is made from a template: its name starts with $TemplatePrefix." }
    if ($Name.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "A clone must not look like a template (no $TemplatePrefix prefix): a run refuses those." }
    if (-not (Test-Database $Template)) { throw "The template $Template does not exist." }
    if (-not (Test-Path (Join-Path $ArtifactsDirectory "datasets/$Template.json"))) { throw "The template $Template has no dataset file: it was not seeded by this tool, or the seed did not finish." }
    if (Test-Database $Name) { throw "The database $Name exists." }

    # The new clone is a run database too: with the existing ones it still has to grow by a run each.
    Assert-DiskBudget @('check', "--Budget:AddedBytes=$(Get-DatabaseBytes $Template)") ((Get-RunDatabaseCount) + 1)
    for ($attempt = 1; $attempt -le $CloneAttempts; $attempt++) {
        # The template has no session once it is frozen; an autovacuum visit can still make the copy refuse once or twice.
        $output = & $CreateDb @PgConnection --strategy=file_copy -T $Template $Name 2>&1
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -eq $CloneAttempts -or "$output" -notmatch 'being accessed by other users') { throw "createdb $Name failed: $output" }
        Write-Host "The template is busy (attempt $attempt of $CloneAttempts); trying again in $CloneRetrySeconds s."
        Start-Sleep -Seconds $CloneRetrySeconds
    }
    # A frozen template refuses connections; its clone must not.
    Set-AllowConnections $Name $true
    $code = Invoke-Tool $null @('dataset', 'clone', "--Load:ArtifactsDirectory=$ArtifactsDirectory", "--Load:Template=$Template", "--Load:Clone=$Name")
    if ($code -ne 0) {
        Remove-LoadDatabase $Name
        throw "The dataset file of $Template was not copied; the clone $Name was dropped."
    }
    Write-Host "Cloned $Template to $Name ($([math]::Round((Get-DatabaseBytes $Name) / 1GB, 2)) GB)."
}

function Invoke-Seed([string] $Profile, [string[]] $Rest) {
    Assert-ProfileName $Profile | Out-Null
    # A variant (a word before the settings) gives the dataset of other settings a template of its own beside the profile's:
    # "seed full large --Load:LargeShare=1" seeds engine_load_seed_full_large.
    $items = @($Rest | Where-Object { $_ })
    $variant = ''
    if ($items.Count -gt 0 -and $items[0] -cnotmatch '^-') {
        $variant = $items[0]
        $items = @($items | Select-Object -Skip 1)
        if ($variant -cnotmatch '^[a-z0-9]+$') { throw 'A seed variant is lower case letters and digits.' }
    }
    # Later arguments replace a value of the profile (--Load:LargeShare=1 seeds the dataset of large-state); the dataset file keeps it.
    $settings = ConvertTo-ToolArguments $items
    # The profile is the first argument: the template's name and the disk plan follow it, and --Load:Name would change neither.
    if (@($settings | Where-Object { $_ -match '^(--|/)?Load:Name(=|$)' }).Count -gt 0) {
        throw "The profile of a seed is its first argument (seed <profile> [variant]), not --Load:Name."
    }
    $database = if ($variant) { "$TemplatePrefix${Profile}_$variant" } else { "$TemplatePrefix$Profile" }
    Assert-LoadName $database
    Assert-ServerSettings
    if (-not (Test-Database $database)) { throw "Create the database first: load.ps1 createdb $database" }
    if (Test-Path (Join-Path $ArtifactsDirectory "datasets/$database.json")) { throw "$database is seeded already: for a new seed, drop it (-Force) and create it again." }

    $seedArguments = @("--Load:Name=$Profile", "--Load:Commit=$(Get-Commit)", "--Load:ArtifactsDirectory=$ArtifactsDirectory") + $settings
    # The gate plans with the profile as the seed reads it: the same arguments, so that an override of the size or of the large-state
    # share is in the plan.
    $estimate = @(
        "--Budget:BytesPerInstance=$BytesPerInstanceEstimate",
        "--Budget:MeasuredLargeShare=$BytesPerInstanceLargeShare",
        "--Budget:BytesPerLargeState=$BytesPerLargeStateEstimate")
    Assert-DiskBudget (@('seed') + $seedArguments + $estimate) (Get-RunDatabaseCount)

    # A frozen template refuses connections: a re-seed opens it again.
    Set-AllowConnections $database $true
    $code = Invoke-Tool $database (@('seed') + $seedArguments)
    if ($code -ne 0) { throw "The seed of $database failed (exit code $code)." }

    # Statistics for the planner and a clean start: the template is what every run starts from.
    Invoke-Sql $database 'VACUUM (ANALYZE)' | Out-Null
    Invoke-Sql $database 'CHECKPOINT' | Out-Null
    # No session may be on a template, or it cannot be cloned (J19).
    Set-AllowConnections $database $false
    Write-Host "Frozen ${database}: $([math]::Round((Get-DatabaseBytes $database) / 1MB, 1)) MB."
}

function Invoke-Host([string] $Roles, [string] $Database, [string[]] $Rest) {
    Assert-LoadName $Database
    Assert-ServerSettings
    if ($Roles -cnotmatch '^(api|worker)(,(api|worker))?$') { throw 'The roles are api, worker or api,worker.' }
    if (-not (Test-Database $Database)) { throw "The database $Database does not exist." }
    $settings = ConvertTo-ToolArguments $Rest
    # A node that serves no API has its own port, so that an api node and a worker node run side by side.
    $port = if ($Roles -ceq 'worker') { $HostWorkerPort } else { $HostApiPort }
    # The node runs as a deployment does: its content root is the build output, so the host's appsettings.json (log levels) is read;
    # from the repository root it was not, and every request was logged at Information. Each node writes its own log file.
    $nodeArguments = @(
        'host', "--Host:Roles=$Roles", "--urls=http://127.0.0.1:$port",
        "--contentRoot=$ToolOutputDirectory", "--LogFile:Path=$(Join-Path $ArtifactsDirectory "logs/node-$port/engine-.log")")
    $code = Invoke-Tool $Database ($nodeArguments + $settings)
    exit $code
}

function Invoke-Run([string] $Scenario, [string] $Database, [string[]] $Rest) {
    Assert-LoadName $Database
    if ($Scenario -cnotmatch '^[a-z][a-z-]{1,30}$') { throw 'A scenario name is lower case letters and hyphens (see docs/performance/README.md).' }
    if ($Scenario -ceq 'outage') { throw $OutageRefusal }
    Assert-ServerSettings
    if ($Database.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "$Database is a seeded template: clone it and run on the clone." }
    if (-not (Test-Database $Database)) { throw "The database $Database does not exist." }
    $settings = ConvertTo-ToolArguments $Rest
    # The nodes are started by load.ps1 host, by the operator. Later arguments win: --Load:ApiUrls and --Load:HostUrls replace these.
    $toolArguments = @(
        'run', $Scenario,
        "--Load:ArtifactsDirectory=$ArtifactsDirectory", "--Load:Commit=$(Get-Commit)", "--Load:Server=$ServerKind",
        "--Load:ApiUrls=http://127.0.0.1:$HostApiPort",
        "--Load:HostUrls=http://127.0.0.1:$HostApiPort,http://127.0.0.1:$HostWorkerPort")
    exit (Invoke-Tool $Database ($toolArguments + $settings))
}

function Invoke-Psql([string] $Database, [string] $Sql) {
    Assert-LoadName $Database
    Assert-Running
    if ($Sql) {
        Invoke-Sql $Database $Sql
    }
    else {
        & $Psql @PgConnection -d $Database
    }
}

function Invoke-Token([string] $Tenant, [string] $User, [string] $Roles, [string] $Groups) {
    $toolArguments = @('token', "--Load:Tenant=$Tenant", "--Load:User=$User", "--Load:Roles=$Roles")
    if ($Groups) { $toolArguments += "--Load:Groups=$Groups" }
    # Only the signing key is needed, not a database.
    Invoke-Tool '' $toolArguments -SigningKey -Output
    if ($LASTEXITCODE -ne 0) { throw 'The token was not made.' }
}

function Invoke-Footprint {
    Assert-Running
    Write-Host 'Load databases (bytes):'
    Invoke-Sql $MaintenanceDatabase "SELECT datname || ' ' || pg_database_size(datname) FROM pg_database WHERE datname LIKE '$($DatabasePrefix)%' ORDER BY 1"
    Write-Host ('load databases bytes    {0}' -f (Get-LoadDatabasesBytes))
    Write-Host ('wal bytes (server)      {0}' -f (Get-WalBytes))
    Write-Host ('artifacts bytes         {0}' -f (Get-DirectoryBytes $ArtifactsDirectory))
    Write-Host ('data drive free bytes   {0}' -f (Get-DataDriveFreeBytes))
    Write-Host ('budget GB               {0}' -f $DiskBudgetGb)
}

# ---- Dispatch ---------------------------------------------------------------------------------------------------------------

function Invoke-LoadVerb([string] $Verb, [string[]] $Items) {
    switch ($Verb) {
        'status' { Invoke-Status }
        'footprint' { Invoke-Footprint }
        'createdb' { Invoke-CreateDb $Items[0] }
        'dropdb' { Invoke-DropDb $Items[0] }
        'clone' { Invoke-Clone $Items[0] $Items[1] }
        'seed' { Invoke-Seed $Items[0] ($Items | Select-Object -Skip 1) }
        'host' { Invoke-Host $Items[0] $Items[1] ($Items | Select-Object -Skip 2) }
        'args' { Join-ToolArguments @($Items) }
        'run' {
            # A refusal of the script is exit code 2, as the tool's own (README): 1 means a verdict failed.
            try { Invoke-Run $Items[0] $Items[1] ($Items | Select-Object -Skip 2) }
            catch { Write-Error -ErrorAction Continue $_; exit 2 }
        }
        'outage' { throw $OutageRefusal }
        'psql' { Invoke-Psql $Items[0] ($Items | Select-Object -Skip 1 | Join-String -Separator ' ') }
        'token' { Invoke-Token $Items[0] $Items[1] $Items[2] ($Items | Select-Object -Skip 3 -First 1) }
        default { Get-Help $PSCommandPath }
    }
}

# Dot-sourced (a test of the functions): the functions are defined, and nothing runs.
if ($MyInvocation.InvocationName -eq '.') { return }

Assert-Settings
Invoke-LoadVerb $Command $Arguments
