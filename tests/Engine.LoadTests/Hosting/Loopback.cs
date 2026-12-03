using System.Net;

namespace Engine.LoadTests.Hosting;

/// <summary>The one test for "this machine": the guard of the database and the listen address of the host both use it.</summary>
internal static class Loopback
{
    /// <summary><c>localhost</c> or a loopback IP address, with or without brackets.</summary>
    public static bool IsHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
}
