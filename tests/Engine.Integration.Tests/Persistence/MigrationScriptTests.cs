using System.Text;
using Engine.Persistence.Migrations;

namespace Engine.Integration.Tests.Persistence;

/// <summary>What the migrator makes of a set of named scripts.</summary>
public class MigrationScriptTests
{
    private static List<SchemaMigrator.Script> Load(params string[] names) =>
        SchemaMigrator.LoadScripts(names.Select(name => (name, Encoding.UTF8.GetBytes($"-- {name}"))));

    [Fact]
    public void Scripts_are_ordered_by_their_number() =>
        Assert.Equal(["0002_b", "0010_a"], Load("0010_a", "0002_b").Select(script => script.Name));

    [Fact]
    public void Two_scripts_with_the_same_number_are_refused()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Load("0002_a", "0001_x", "0002_b"));

        Assert.Contains("0002_a", exception.Message, StringComparison.Ordinal);
        Assert.Contains("0002_b", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("1_initial")]
    [InlineData("00001_initial")]
    [InlineData("0001-initial")]
    [InlineData("000x_initial")]
    [InlineData("0001_")]
    public void A_script_not_named_by_number_and_name_is_refused(string name)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Load(name));

        Assert.Contains($"'{name}'", exception.Message, StringComparison.Ordinal);
    }
}
