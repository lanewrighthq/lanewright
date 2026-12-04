using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Engine.LoadTests.Database;

namespace Engine.LoadTests.Results;

/// <summary>Collects the <see cref="EnvironmentInfo"/> of a run: this machine's class, the server's version and settings, the build.</summary>
internal static class EnvironmentProbe
{
    private const string WindowsProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string WindowsProcessorName = "ProcessorNameString";
    private const string LinuxCpuInfo = "/proc/cpuinfo";
    private const string LinuxModelPrefix = "model name";
    private const string ProcessorIdentifierVariable = "PROCESSOR_IDENTIFIER";
    private const string ServerVersionSetting = "server_version";
    private const string UnknownText = "unknown";

    private const string DebugBuild = "Debug";
    private const string ReleaseBuild = "Release";

    /// <param name="server">Where the server runs, as the operator said: <see cref="Validity.PreparedServer"/> from <c>load.ps1</c>, or <c>native</c>.</param>
    /// <param name="topology">What the operator says the nodes are.</param>
    public static async Task<EnvironmentInfo> CollectAsync(
        DatabaseStats stats, string commit, string server, string topology, int nodes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stats);

        var settings = await stats.SettingsAsync(ct);
        return new EnvironmentInfo(
            Cpu(),
            Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            RuntimeInformation.OSDescription,
            settings.GetValueOrDefault(ServerVersionSetting, UnknownText),
            settings,
            server,
            nodes,
            topology,
            BuildConfiguration(),
            commit);
    }

    // The tool itself is what a Debug build slows down: the report says which one made the numbers.
    private static string BuildConfiguration() =>
        typeof(EnvironmentProbe).Assembly.GetCustomAttribute<DebuggableAttribute>() is { IsJITOptimizerDisabled: true } ? DebugBuild : ReleaseBuild;

    private static string Cpu()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(WindowsProcessorKey);
            if (key?.GetValue(WindowsProcessorName) is string name)
            {
                return name.Trim();
            }
        }
        else if (File.Exists(LinuxCpuInfo))
        {
            var line = File.ReadLines(LinuxCpuInfo).FirstOrDefault(text => text.StartsWith(LinuxModelPrefix, StringComparison.Ordinal));
            if (line?.Split(':', 2) is [_, var model])
            {
                return model.Trim();
            }
        }

        return Environment.GetEnvironmentVariable(ProcessorIdentifierVariable) ?? UnknownText;
    }
}
