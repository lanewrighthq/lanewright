using System.Diagnostics;
using System.Text.Json;

namespace Engine.Integration.Tests.Load;

/// <summary>What one run of PowerShell printed, and how it ended.</summary>
internal sealed record ScriptRun(int ExitCode, string Output, string Error)
{
    /// <summary>The calls of the tool the harness recorded, in order.</summary>
    public IReadOnlyList<ToolCall> ToolCalls =>
    [
        .. Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith('{'))
            .Select(line => JsonSerializer.Deserialize<ToolCall>(line)!),
    ];
}

/// <summary>One call of the tool as the script made it: the database it got, and its arguments.</summary>
internal sealed record ToolCall(string Database, string[] Arguments);

/// <summary>
/// Runs <c>env/load.ps1</c> in PowerShell 7: as the operator does (<see cref="RunAsync"/>), or through the script's own dispatch with the
/// server, git and the tool replaced (<see cref="RunVerbAsync"/>), so that a test sees what the script would hand the tool and never
/// touches a server or builds the tool.
/// </summary>
internal static class LoadScript
{
    public const string ScriptPath = "env/load.ps1";

    // Dot-sources the script (which then defines its functions and runs nothing), replaces what reaches outside, and runs one verb.
    // Each call of the tool prints its database and arguments as one JSON line and answers 0.
    private const string Harness = """
        [CmdletBinding()]
        param(
            [Parameter(Position = 0)] [string] $Script,
            [Parameter(Position = 1)] [string] $Artifacts,
            [Parameter(Position = 2)] [string] $Verb,
            [Parameter(Position = 3, ValueFromRemainingArguments = $true)] [string[]] $Items = @()
        )
        . $Script
        $ArtifactsDirectory = $Artifacts
        function Assert-ServerSettings { }
        function Assert-Running { }
        function Test-Database([string] $Database) { return $true }
        function Set-AllowConnections([string] $Database, [bool] $Allow) { }
        function Invoke-Sql([string] $Database, [string] $Sql) { return '0' }
        function Get-DatabaseBytes([string] $Database) { return 0 }
        function Get-RunDatabaseCount { return 0 }
        function Get-UsedBytes { return 0 }
        function Get-WalBytes { return 0 }
        function Get-WalCapBytes { return 0 }
        function Get-DataDriveFreeBytes { return 0 }
        function Get-Commit { return 'abc1234' }
        function Invoke-Tool([string] $Database, [string[]] $ToolArguments, [switch] $SigningKey, [switch] $Output) {
            [Console]::Out.WriteLine((ConvertTo-Json -Compress -InputObject ([ordered]@{ Database = $Database; Arguments = @($ToolArguments) })))
            return 0
        }
        Invoke-LoadVerb $Verb $Items
        """;

    private static readonly string[] PowerShellNames = ["pwsh", "pwsh.exe"];

    /// <summary>PowerShell 7 on the path, or <c>null</c>: the script needs it as well.</summary>
    public static string? PowerShell { get; } = PowerShellNames.FirstOrDefault(name =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator).Any(folder => File.Exists(Path.Combine(folder, name))));

    public const string NoPowerShell = "PowerShell 7 is not installed: the script needs it as well.";

    /// <summary>The script with these arguments, as the operator runs it.</summary>
    public static Task<ScriptRun> RunAsync(params string[] arguments) => StartAsync([LoadFiles.PathOf(ScriptPath), .. arguments]);

    /// <summary>One verb of the script through its own dispatch, with the server, git and the tool replaced.</summary>
    public static async Task<ScriptRun> RunVerbAsync(string verb, params string[] arguments)
    {
        var folder = Directory.CreateTempSubdirectory("load-script-").FullName;
        try
        {
            var harness = Path.Combine(folder, "harness.ps1");
            await File.WriteAllTextAsync(harness, Harness, TestContext.Current.CancellationToken);
            return await StartAsync([harness, LoadFiles.PathOf(ScriptPath), Path.Combine(folder, "artifacts"), verb, .. arguments]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<ScriptRun> StartAsync(string[] fileAndArguments)
    {
        var start = new ProcessStartInfo(PowerShell ?? throw new InvalidOperationException(NoPowerShell))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])["-NoProfile", "-File", .. fileAndArguments])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return new ScriptRun(process.ExitCode, await output, await error);
    }
}
