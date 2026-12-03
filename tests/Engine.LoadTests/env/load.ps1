#Requires -Version 7.0
<#
.SYNOPSIS
    The environment and the database lifecycle of the load test (Plan 5). Thin: the logic lives in the Engine.LoadTests tool.

.DESCRIPTION
    A dedicated PostgreSQL 18 in Docker (127.0.0.1, never the shared server on port 5432), named databases engine_load_*, a seeded
    template per profile and clones of it. Secrets are made once into artifacts/load/.env (git-ignored) and reach the tool only
    as environment variables of its own process; nothing here prints them.

    load.ps1 up | down | destroy -Force | status | footprint
    load.ps1 createdb <name> | dropdb <name> [-Force] | clone <template> <name>
    load.ps1 seed <profile>                       seeds engine_load_seed_<profile> (created with createdb first), then freezes it
    load.ps1 host <api|worker|api,worker> <database> [--Key=Value ...]
    load.ps1 run <scenario> <database> [--Key=Value ...]   drives the nodes that are running; writes artifacts/load/<run id>/
    load.ps1 args [--Key=Value ...]                        prints the arguments the tool would get (how PowerShell split them, joined again)
    load.ps1 outage pause|stop <seconds>                   the outage scenario: the load PostgreSQL only, then back
    load.ps1 psql <database> [sql]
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

# ---- Settings: the only place these are typed (the server settings are in docker-compose.yml) --------------------------------

# The disk the load environment may take, in GB (T4). Checked before every seed and every clone.
$DiskBudgetGb = 80
# What a seeded instance takes on disk, history included, in bytes: the 1 % seed of 2026-12-02 measured 6,755 (G2), rounded up.
$BytesPerInstanceEstimate = 7000
# What one 30-minute run adds to its database, in GB (2^30): history, summaries and dead rows, 16.4 in the Task 1 report, rounded up.
# Every run database is counted with it, so two of them at once are refused (T4). Replace it by the measured value after Task 3.
$RunGrowthGb = 17
$PgPort = 55432
$HostApiPort = 5080
$HostWorkerPort = 5081
# The longest outage the script makes, in seconds.
$OutageMaxSeconds = 300
# How long the server gets to answer again after an outage, in seconds.
$OutageRecoverySeconds = 120
$ComposeProject = 'bpmn-load'
$ContainerName = 'bpmn-load-pg'
$CloneAttempts = 5
$CloneRetrySeconds = 3

# The guard of the tool (DatabaseGuard) checks the same rules; a test compares the two.
$DatabaseNamePattern = '^engine_load_[a-z0-9_]{1,40}$'
$DatabasePrefix = 'engine_load_'
$TemplatePrefix = 'engine_load_seed_'
$SharedServerPort = 5432

$ToolDirectory = Split-Path -Parent $PSScriptRoot
$RepoRoot = (Resolve-Path (Join-Path $ToolDirectory '../..')).Path
$ArtifactsDirectory = Join-Path $RepoRoot 'artifacts/load'
$EnvFile = Join-Path $ArtifactsDirectory '.env'
$ComposeFile = Join-Path $PSScriptRoot 'docker-compose.yml'
$ToolProject = Join-Path $ToolDirectory 'Engine.LoadTests.csproj'
$PgDataDirectory = '/var/lib/postgresql'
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

# ---- Checks -----------------------------------------------------------------------------------------------------------------

# The two things that can change: the port setting above, and the port mapping of the compose file.
function Assert-Settings {
    if ($PgPort -eq $SharedServerPort -or $PgPort -lt 1024 -or $PgPort -gt 65535) {
        throw "Refusing port ${PgPort}: it is the shared PostgreSQL server's, or not a user port."
    }
    $mapping = Select-String -Path $ComposeFile -Pattern ':5432"' -SimpleMatch | Select-Object -First 1
    if (-not $mapping -or $mapping.Line.Trim() -notmatch '^- "127\.0\.0\.1:\$\{LOAD_PG_PORT') {
        throw 'The compose file must publish the server on 127.0.0.1 and the port setting only.'
    }
}

function Assert-LoadName([string] $Name) {
    if ($Name -cnotmatch $DatabaseNamePattern) {
        throw "A load database name matches $DatabaseNamePattern."
    }
}

function Assert-Running {
    $state = docker inspect -f '{{.State.Running}}' $ContainerName 2>$null
    if ($LASTEXITCODE -ne 0 -or $state -ne 'true') {
        throw "The load PostgreSQL ($ContainerName) is not running: load.ps1 up"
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
    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(24)
    $secret = ([Convert]::ToHexString($bytes)).ToLowerInvariant()
    $signing = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Set-Content -Path $EnvFile -Value @("POSTGRES_PASSWORD=$secret", "Load__SigningKey=$signing") -Encoding ascii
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

# ---- Docker -----------------------------------------------------------------------------------------------------------------

function Invoke-Compose([string[]] $ComposeArguments) {
    Initialize-Env
    $env:LOAD_PG_PORT = "$PgPort"
    try {
        docker compose -p $ComposeProject -f $ComposeFile --env-file $EnvFile @ComposeArguments
        if ($LASTEXITCODE -ne 0) { throw "docker compose $($ComposeArguments[0]) failed." }
    }
    finally {
        Remove-Item Env:LOAD_PG_PORT -ErrorAction Ignore
    }
}

# Runs psql in the container (its local socket needs no password) and returns the output lines.
function Invoke-Sql([string] $Database, [string] $Sql) {
    $output = docker exec -i $ContainerName psql -U postgres -d $Database -X -q -At -v ON_ERROR_STOP=1 -c $Sql
    if ($LASTEXITCODE -ne 0) { throw "psql failed on $Database." }
    return $output
}

function Get-DatabaseBytes([string] $Database) {
    return [long] (Invoke-Sql 'postgres' "SELECT pg_database_size('$Database')")
}

function Test-Database([string] $Database) {
    return (Invoke-Sql 'postgres' "SELECT count(*) FROM pg_database WHERE datname = '$Database'") -eq '1'
}

function Set-AllowConnections([string] $Database, [bool] $Allow) {
    $flag = if ($Allow) { 'true' } else { 'false' }
    Invoke-Sql 'postgres' "ALTER DATABASE `"$Database`" WITH ALLOW_CONNECTIONS $flag" | Out-Null
}

# ---- The tool ---------------------------------------------------------------------------------------------------------------

function Build-Tool {
    if ($script:ToolBuilt) { return }
    dotnet build $ToolProject -c Release -nologo -v quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The load tool did not build.' }
    $script:ToolBuilt = $true
}

# Runs a verb of the tool. The database and the signing key reach it as environment variables of its own process only.
function Invoke-Tool([string] $Database, [string[]] $ToolArguments) {
    Build-Tool
    $dll = Join-Path $ToolDirectory 'bin/Release/net10.0/Engine.LoadTests.dll'
    $names = @()
    if ($Database) {
        $secrets = Read-Env
        $env:Engine__ConnectionString = "Host=127.0.0.1;Port=$PgPort;Database=$Database;Username=postgres;Password=$($secrets['POSTGRES_PASSWORD'])"
        $env:Load__SigningKey = $secrets['Load__SigningKey']
        $names = @('Engine__ConnectionString', 'Load__SigningKey')
    }
    try {
        # The tool's output goes to the console; only the exit code is returned.
        & dotnet $dll @ToolArguments | Out-Host
        return $LASTEXITCODE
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

function Get-VolumeBytes {
    $line = docker exec $ContainerName du -sk $PgDataDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Could not measure the data volume.' }
    return [long] (($line -split '\s+')[0]) * 1024
}

function Get-ImageBytes {
    $image = docker inspect -f '{{.Image}}' $ContainerName
    return [long] (docker image inspect -f '{{.Size}}' $image)
}

function Get-WalBytes {
    $line = docker exec $ContainerName du -sk "$PgDataDirectory/18/docker/pg_wal"
    if ($LASTEXITCODE -ne 0) { throw 'Could not measure the write-ahead log.' }
    return [long] (($line -split '\s+')[0]) * 1024
}

# The most the log may take: the server's own max_wal_size (set once, in the compose file), in bytes.
function Get-WalCapBytes {
    return [long] (Invoke-Sql 'postgres' "SELECT setting::bigint * 1024 * 1024 FROM pg_settings WHERE name = 'max_wal_size'")
}

# The databases a run starts on (clones), not the seeded templates: each is still to grow by one run.
function Get-RunDatabaseCount {
    $pattern = '^' + $DatabasePrefix
    return [long] (Invoke-Sql 'postgres' "SELECT count(*) FROM pg_database WHERE datname ~ '$pattern' AND datname !~ '^$TemplatePrefix'")
}

function Get-UsedBytes {
    return (Get-VolumeBytes) + (Get-DirectoryBytes $ArtifactsDirectory) + (Get-ImageBytes)
}

# Asks the tool (the verb "budget check") whether what is on disk now, plus what the step adds, plus the growth the run databases
# still have in front of them, plus the log up to its cap, stays inside the budget.
function Assert-DiskBudget([long] $AddedBytes, [long] $RunDatabasesAfter) {
    $used = Get-UsedBytes
    $code = Invoke-Tool $null @(
        'budget', 'check',
        "--Budget:UsedBytes=$used",
        "--Budget:AddedBytes=$AddedBytes",
        "--Budget:RunDatabasesAfter=$RunDatabasesAfter",
        "--Budget:RunGrowthBytes=$($RunGrowthGb * 1GB)",
        "--Budget:WalBytes=$(Get-WalBytes)",
        "--Budget:WalCapBytes=$(Get-WalCapBytes)",
        "--Budget:LimitGb=$DiskBudgetGb")
    if ($code -ne 0) { throw "Stopped by the disk budget of $DiskBudgetGb GB; see the line above." }
}

# ---- Commands ---------------------------------------------------------------------------------------------------------------

function Invoke-Up {
    Invoke-Compose @('up', '-d', '--wait')
    Invoke-Status
}

function Invoke-Down {
    Invoke-Compose @('down')
}

function Invoke-Destroy {
    if (-not $Force) { throw 'destroy removes the data volume and every load database: run it with -Force, and only with the owner''s word.' }
    Invoke-Compose @('down', '--volumes')
    Write-Host 'The volume is gone. To give the disk back, compact docker_data.vhdx (Docker Desktop stopped, then Optimize-VHD or diskpart compact vdisk).'
}

function Invoke-Status {
    Assert-Running
    foreach ($setting in 'server_version', 'shared_preload_libraries', 'fsync', 'synchronous_commit', 'full_page_writes', 'data_checksums',
        'io_method', 'wal_compression', 'default_toast_compression', 'max_connections', 'shared_buffers', 'effective_cache_size',
        'max_wal_size', 'min_wal_size', 'track_io_timing', 'track_wal_io_timing', 'pg_stat_statements.max', 'pg_stat_statements.track') {
        Write-Host ('{0,-28} {1}' -f $setting, (Invoke-Sql 'postgres' "SHOW $setting"))
    }
    Write-Host ('{0,-28} {1}' -f 'port (loopback only)', $PgPort)
}

function Invoke-CreateDb([string] $Name) {
    Assert-LoadName $Name
    Assert-Running
    if (Test-Database $Name) { throw "The database $Name exists." }
    docker exec $ContainerName createdb -U postgres $Name
    if ($LASTEXITCODE -ne 0) { throw "createdb $Name failed." }
    # The extension is per database; a template that has it gives it to every clone (T5). Without it the database is useless
    # and would be reported as existing: drop it again, and fail.
    try {
        Invoke-Sql $Name 'CREATE EXTENSION IF NOT EXISTS pg_stat_statements' | Out-Null
    }
    catch {
        docker exec $ContainerName dropdb -U postgres --if-exists $Name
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
    docker exec $ContainerName dropdb -U postgres --if-exists $Name
    if ($LASTEXITCODE -ne 0) { throw "dropdb $Name failed." }
    $info = Join-Path $ArtifactsDirectory "datasets/$Name.json"
    if (Test-Path $info) { Remove-Item $info }
    Write-Host "Dropped $Name."
}

function Invoke-Clone([string] $Template, [string] $Name) {
    Assert-LoadName $Template
    Assert-LoadName $Name
    Assert-Running
    if (-not $Template.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "A clone is made from a template: its name starts with $TemplatePrefix." }
    if ($Name.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "A clone must not look like a template (no $TemplatePrefix prefix): a run refuses those." }
    if (-not (Test-Database $Template)) { throw "The template $Template does not exist." }
    if (-not (Test-Path (Join-Path $ArtifactsDirectory "datasets/$Template.json"))) { throw "The template $Template has no dataset file: it was not seeded by this tool, or the seed did not finish." }
    if (Test-Database $Name) { throw "The database $Name exists." }

    # The new clone is a run database too: with the existing ones it still has to grow by a run each.
    Assert-DiskBudget (Get-DatabaseBytes $Template) ((Get-RunDatabaseCount) + 1)
    for ($attempt = 1; $attempt -le $CloneAttempts; $attempt++) {
        # The template has no session once it is frozen; an autovacuum visit can still make the copy refuse once or twice.
        $output = docker exec $ContainerName createdb -U postgres --strategy=file_copy -T $Template $Name 2>&1
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -eq $CloneAttempts -or "$output" -notmatch 'being accessed by other users') { throw "createdb $Name failed: $output" }
        Write-Host "The template is busy (attempt $attempt of $CloneAttempts); trying again in $CloneRetrySeconds s."
        Start-Sleep -Seconds $CloneRetrySeconds
    }
    # A frozen template refuses connections; its clone must not.
    Set-AllowConnections $Name $true
    $code = Invoke-Tool $null @('dataset', 'clone', "--Load:ArtifactsDirectory=$ArtifactsDirectory", "--Load:Template=$Template", "--Load:Clone=$Name")
    if ($code -ne 0) {
        docker exec $ContainerName dropdb -U postgres --if-exists $Name
        throw "The dataset file of $Template was not copied; the clone $Name was dropped."
    }
    Write-Host "Cloned $Template to $Name ($([math]::Round((Get-DatabaseBytes $Name) / 1GB, 2)) GB)."
}

function Invoke-Seed([string] $Profile) {
    $profileFile = Assert-ProfileName $Profile
    $database = "$TemplatePrefix$Profile"
    Assert-LoadName $database
    Assert-Running
    if (-not (Test-Database $database)) { throw "Create the database first: load.ps1 createdb $database" }
    if (Test-Path (Join-Path $ArtifactsDirectory "datasets/$database.json")) { throw "$database is seeded already: for a new seed, drop it (-Force) and create it again." }

    $instances = [long] ((Get-Content $profileFile -Raw | ConvertFrom-Json).Load.ActiveInstances)
    Assert-DiskBudget ($instances * $BytesPerInstanceEstimate) (Get-RunDatabaseCount)

    # A frozen template refuses connections: a re-seed opens it again.
    Set-AllowConnections $database $true
    $commit = (git -C $RepoRoot rev-parse --short HEAD)
    $code = Invoke-Tool $database @('seed', "--Load:Name=$Profile", "--Load:Commit=$commit", "--Load:ArtifactsDirectory=$ArtifactsDirectory")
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
    Assert-Running
    if ($Roles -cnotmatch '^(api|worker)(,(api|worker))?$') { throw 'The roles are api, worker or api,worker.' }
    if (-not (Test-Database $Database)) { throw "The database $Database does not exist." }
    $Rest = Join-ToolArguments @($Rest | Where-Object { $_ })
    # A node that serves no API has its own port, so that an api node and a worker node run side by side.
    $port = if ($Roles -ceq 'worker') { $HostWorkerPort } else { $HostApiPort }
    $code = Invoke-Tool $Database (@('host', "--Host:Roles=$Roles", "--urls=http://127.0.0.1:$port") + $Rest)
    exit $code
}

function Invoke-Run([string] $Scenario, [string] $Database, [string[]] $Rest) {
    Assert-LoadName $Database
    Assert-Running
    if ($Scenario -cnotmatch '^[a-z][a-z-]{1,30}$') { throw 'A scenario name is lower case letters and hyphens (see docs/performance/README.md).' }
    if ($Database.StartsWith($TemplatePrefix, [StringComparison]::Ordinal)) { throw "$Database is a seeded template: clone it and run on the clone." }
    if (-not (Test-Database $Database)) { throw "The database $Database does not exist." }
    $Rest = Join-ToolArguments @($Rest | Where-Object { $_ })
    $commit = (git -C $RepoRoot rev-parse --short HEAD)
    # The nodes are started by load.ps1 host, by the operator. Later arguments win: --Load:ApiUrls and --Load:HostUrls replace these.
    $toolArguments = @(
        'run', $Scenario,
        "--Load:ArtifactsDirectory=$ArtifactsDirectory", "--Load:Commit=$commit", '--Load:Server=docker',
        "--Load:ApiUrls=http://127.0.0.1:$HostApiPort",
        "--Load:HostUrls=http://127.0.0.1:$HostApiPort,http://127.0.0.1:$HostWorkerPort")
    exit (Invoke-Tool $Database ($toolArguments + $Rest))
}

# The outage scenario: only the load PostgreSQL, only for the seconds asked, and it is put back whatever happens.
function Invoke-Outage([string] $Mode, [string] $Seconds) {
    Assert-Running
    $length = 0
    if ($Mode -cnotin @('pause', 'stop') -or -not [int]::TryParse($Seconds, [ref] $length) -or $length -lt 1 -or $length -gt $OutageMaxSeconds) {
        throw "Usage: load.ps1 outage pause|stop <1 to $OutageMaxSeconds seconds>"
    }
    try {
        if ($Mode -ceq 'pause') { docker pause $ContainerName | Out-Null } else { docker stop $ContainerName | Out-Null }
        if ($LASTEXITCODE -ne 0) { throw "docker $Mode failed." }
        Write-Host "The load PostgreSQL is down ($Mode) for $length seconds."
        Start-Sleep -Seconds $length
    }
    finally {
        if ($Mode -ceq 'pause') { docker unpause $ContainerName | Out-Null } else { docker start $ContainerName | Out-Null }
    }
    $deadline = (Get-Date).AddSeconds($OutageRecoverySeconds)
    while ((docker inspect -f '{{.State.Health.Status}}' $ContainerName) -ne 'healthy') {
        if ((Get-Date) -gt $deadline) { throw "The load PostgreSQL did not become healthy within $OutageRecoverySeconds seconds." }
        Start-Sleep -Seconds 1
    }
    Write-Host 'The load PostgreSQL is back.'
}

function Invoke-Psql([string] $Database, [string] $Sql) {
    Assert-LoadName $Database
    Assert-Running
    if ($Sql) {
        Invoke-Sql $Database $Sql
    }
    else {
        docker exec -it $ContainerName psql -U postgres -d $Database
    }
}

function Invoke-Token([string] $Tenant, [string] $User, [string] $Roles, [string] $Groups) {
    $toolArguments = @('token', "--Load:Tenant=$Tenant", "--Load:User=$User", "--Load:Roles=$Roles")
    if ($Groups) { $toolArguments += "--Load:Groups=$Groups" }
    # Only the signing key is needed, not a database.
    $secrets = Read-Env
    $env:Load__SigningKey = $secrets['Load__SigningKey']
    try {
        Build-Tool
        & dotnet (Join-Path $ToolDirectory 'bin/Release/net10.0/Engine.LoadTests.dll') @toolArguments
        if ($LASTEXITCODE -ne 0) { throw 'The token was not made.' }
    }
    finally {
        Remove-Item Env:Load__SigningKey -ErrorAction Ignore
    }
}

function Invoke-Footprint {
    Assert-Running
    Write-Host 'Databases (bytes):'
    Invoke-Sql 'postgres' "SELECT datname || ' ' || pg_database_size(datname) FROM pg_database WHERE datname LIKE 'engine_load_%' ORDER BY 1"
    Write-Host ('volume bytes            {0}' -f (Get-VolumeBytes))
    Write-Host ('wal bytes               {0}' -f (Get-WalBytes))
    Write-Host ('artifacts bytes         {0}' -f (Get-DirectoryBytes $ArtifactsDirectory))
    Write-Host ('image bytes             {0}' -f (Get-ImageBytes))
    Write-Host ('budget GB               {0}' -f $DiskBudgetGb)
    $disk = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Docker') -Recurse -Filter 'docker_data.vhdx' -File -ErrorAction Ignore | Select-Object -First 1
    if ($disk) { Write-Host ('docker_data.vhdx bytes  {0}' -f $disk.Length) } else { Write-Host 'docker_data.vhdx        not found under %LOCALAPPDATA%\Docker' }
}

# ---- Dispatch ---------------------------------------------------------------------------------------------------------------

Assert-Settings
switch ($Command) {
    'up' { Invoke-Up }
    'down' { Invoke-Down }
    'destroy' { Invoke-Destroy }
    'status' { Invoke-Status }
    'footprint' { Invoke-Footprint }
    'createdb' { Invoke-CreateDb $Arguments[0] }
    'dropdb' { Invoke-DropDb $Arguments[0] }
    'clone' { Invoke-Clone $Arguments[0] $Arguments[1] }
    'seed' { Invoke-Seed $Arguments[0] }
    'host' { Invoke-Host $Arguments[0] $Arguments[1] ($Arguments | Select-Object -Skip 2) }
    'args' { Join-ToolArguments @($Arguments) }
    'run' { Invoke-Run $Arguments[0] $Arguments[1] ($Arguments | Select-Object -Skip 2) }
    'outage' { Invoke-Outage $Arguments[0] $Arguments[1] }
    'psql' { Invoke-Psql $Arguments[0] ($Arguments | Select-Object -Skip 1 | Join-String -Separator ' ') }
    'token' { Invoke-Token $Arguments[0] $Arguments[1] $Arguments[2] ($Arguments | Select-Object -Skip 3 -First 1) }
    default { Get-Help $PSCommandPath }
}
