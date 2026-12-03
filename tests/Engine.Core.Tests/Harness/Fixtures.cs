namespace Engine.Core.Tests.Harness;

/// <summary>Reads the files under <c>Fixtures/</c>, which the build copies next to the tests.</summary>
public static class Fixtures
{
    public static string Read(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName));
}
