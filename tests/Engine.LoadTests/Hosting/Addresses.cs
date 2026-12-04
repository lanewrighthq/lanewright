namespace Engine.LoadTests.Hosting;

/// <summary>The one reader of an address list (<c>urls</c> of a node, <c>Load:ApiUrls</c> of a run) and of the host in an address.</summary>
internal static class Addresses
{
    private static readonly char[] Separators = [',', ';'];

    public static IReadOnlyList<string> Split(string? text) =>
        (text ?? string.Empty).Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The host part of "scheme://host:port": a wildcard or a name is returned as it is, whatever the port.</summary>
    public static string HostOf(string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal);
        var authority = start < 0 ? url : url[(start + 3)..];
        authority = authority.Split('/')[0];
        authority = authority[(authority.LastIndexOf('@') + 1)..];
        return authority.StartsWith('[')
            ? authority[..(authority.IndexOf(']', StringComparison.Ordinal) + 1)]
            : authority.Split(':')[0];
    }

    public static bool IsLoopback(string url) => Loopback.IsHost(HostOf(url));
}
