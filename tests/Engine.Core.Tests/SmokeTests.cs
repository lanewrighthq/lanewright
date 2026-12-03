using System.Reflection;

namespace Engine.Core.Tests;

public class SmokeTests
{
    [Theory]
    [InlineData("Engine.Core")]
    [InlineData("Engine.Expressions")]
    public void Engine_assembly_loads(string assemblyName) =>
        Assert.Equal(assemblyName, Assembly.Load(assemblyName).GetName().Name);
}
