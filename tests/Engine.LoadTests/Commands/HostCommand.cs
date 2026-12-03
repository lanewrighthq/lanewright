using Engine.LoadTests.Hosting;
using Microsoft.Extensions.Hosting;

namespace Engine.LoadTests.Commands;

/// <summary>Runs the load host until it is stopped. The arguments are the host's own configuration.</summary>
internal static class HostCommand
{
    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        await using var app = LoadHost.Build(args);
        await app.StartAsync(ct);
        // The addresses are loopback and carry no secret.
        Console.WriteLine($"Load host listening on {string.Join(", ", app.Urls)}. Ctrl+C stops it.");
        await app.WaitForShutdownAsync(ct);
        return LoadProgram.Done;
    }
}
