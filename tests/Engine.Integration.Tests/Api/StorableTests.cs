using System.ComponentModel.DataAnnotations;
using Engine.Api.Http;

namespace Engine.Integration.Tests.Api;

public class StorableTests
{
    [Theory]
    [InlineData("hr", true)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("hr\u0000", false)]
    [InlineData("\u0000", false)]
    public void Storable_attribute_follows_the_runtime_rule(string? value, bool valid) =>
        Assert.Equal(valid, new StorableAttribute().IsValid(value));

    // Built here: theory data would replace a lone surrogate on its way to the test.
    [Theory]
    [InlineData(0xD800, false)]
    [InlineData(0xDC00, false)]
    public void A_lone_surrogate_is_not_storable(int surrogate, bool valid) =>
        Assert.Equal(valid, new StorableAttribute().IsValid($"a{(char)surrogate}b"));

    [Fact]
    public void A_pair_of_surrogates_is_storable() => Assert.True(new StorableAttribute().IsValid("😀"));

    [Fact]
    public void The_message_names_the_member_and_never_the_value()
    {
        var model = new Model { Name = "secret\u0000" };
        var context = new ValidationContext(model) { MemberName = nameof(Model.Name) };

        var result = new StorableAttribute().GetValidationResult(model.Name, context);

        Assert.NotNull(result);
        Assert.Contains("Name", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.ErrorMessage, StringComparison.Ordinal);
    }

    private sealed class Model
    {
        [Storable]
        public string? Name { get; set; }
    }
}
