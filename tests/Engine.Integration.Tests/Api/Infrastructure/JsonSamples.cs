namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>JSON text that tests cannot write as a constant.</summary>
public static class JsonSamples
{
    /// <summary>An object nested the given number of levels deep: <c>{"n":{"n":1}}</c> for 2.</summary>
    public static string Nested(int depth) =>
        string.Concat(Enumerable.Repeat("""{"n":""", depth)) + "1" + new string('}', depth);
}