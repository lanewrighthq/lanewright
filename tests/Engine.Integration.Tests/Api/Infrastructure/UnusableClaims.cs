namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>The identity claims the engine refuses (Review Focus 3), for the resolver's and the endpoint's tests alike.</summary>
public static class UnusableClaims
{
    /// <summary>(claim name, value); a null value leaves the claim out.</summary>
    public static TheoryData<string, string?> Rows => new()
    {
        { "tenant", "a/b" },
        { "tenant", "t\u0000" },
        { "tenant", new string('a', 65) },
        { "tenant", "" },
        { "tenant", "-t" },
        { "tenant", "t1\n" },
        { "sub", null },
        { "sub", "" },
        { "sub", "  " },
        { "sub", new string('a', 257) },
        { "groups", "hr\u0000" },
        { "groups", new string('g', 257) },
    };
}
