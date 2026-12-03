using Engine.Runtime;
using Engine.Runtime.Commands;

namespace Engine.Integration.Tests.Runtime;

public class CommandPrimitivesTests
{
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(6, 160)]
    [InlineData(7, 200)]
    [InlineData(1000, 200)]
    public void Exponential_backoff_doubles_up_to_its_cap(int attempt, int milliseconds) => Assert.Equal(
        TimeSpan.FromMilliseconds(milliseconds),
        Backoff.Exponential(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(200), attempt));

    [Fact]
    public void Zero_base_never_waits() =>
        Assert.Equal(TimeSpan.Zero, Backoff.Exponential(TimeSpan.Zero, TimeSpan.FromSeconds(1), 30));

    [Theory]
    [InlineData("", true)]
    [InlineData("ğüşİöç €", true)]
    [InlineData("😀 pair", true)]
    [InlineData("a\0b", false)]
    [InlineData("a{H}", false)]
    [InlineData("{L}a", false)]
    [InlineData("{H}{H}{L}", false)]
    [InlineData("{H}{L}", true)]
    public void Storable_text_has_no_nul_and_no_lone_surrogate(string text, bool storable) =>
        Assert.Equal(storable, StorableText.IsStorable(Surrogates(text)));

    [Theory]
    [InlineData("ok 😀", "ok 😀")]
    [InlineData("a\0b", "a�b")]
    [InlineData("a{H}b{L}", "a�b�")]
    [InlineData("{H}{H}{L}", "�{H}{L}")]
    public void Sanitize_replaces_each_unstorable_character(string text, string expected) =>
        Assert.Equal(Surrogates(expected), StorableText.Sanitize(Surrogates(text)));

    // Test data cannot carry a lone surrogate (the runner replaces it), so {H} and {L} stand for the two halves.
    internal static string Surrogates(string text) =>
        text.Replace("{H}", "\ud800", StringComparison.Ordinal).Replace("{L}", "\udc00", StringComparison.Ordinal);
}
