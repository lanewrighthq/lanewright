using System.Text.Json.Nodes;
using Engine.Core.Expressions;
using Engine.Expressions;

namespace Engine.Core.Tests.Expressions;

public class ValueTemplateTests
{
    private static readonly ExpressionCompiler C = new();

    private static EvaluationContext Ctx(JsonObject? vars = null) =>
        new(vars ?? [], new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Literal_template_returns_text() =>
        Assert.Equal("ali", ValueTemplate.Parse("ali", C).EvaluateString(Ctx()));

    [Fact]
    public void Expression_template_reads_variable() => Assert.Equal(
        "veli",
        ValueTemplate.Parse("${initiator}", C).EvaluateString(Ctx(new() { ["initiator"] = "veli" })));

    [Theory]
    [InlineData("ali", false)]
    [InlineData("${initiator}", true)]
    [InlineData("$initiator", false)]
    [InlineData("{initiator}", false)]
    [InlineData("", false)]
    public void Only_a_whole_placeholder_is_an_expression(string raw, bool expected)
    {
        var template = ValueTemplate.Parse(raw, C);

        Assert.Equal(expected, template.IsExpression);
        if (!expected)
        {
            Assert.Equal((object)raw, template.Evaluate(Ctx()));
        }
    }

    [Theory]
    [InlineData("${}")]
    [InlineData("${1 +}")]
    [InlineData("${a}-${b}")]
    // Only a whole value can be an expression; "${" anywhere else would be read as text by mistake.
    [InlineData("user-${initiator}")]
    [InlineData("${initiator} ")]
    [InlineData("${initiator")]
    [InlineData("hr,${dept}")]
    public void Malformed_expression_is_rejected_at_parse(string raw) =>
        Assert.Throws<ExpressionSyntaxException>(() => ValueTemplate.Parse(raw, C));

    [Fact]
    public void Syntax_error_position_is_an_index_in_the_raw_value()
    {
        const string raw = "${a $ b}";

        var error = Assert.Throws<ExpressionSyntaxException>(() => ValueTemplate.Parse(raw, C));

        Assert.Equal(raw.IndexOf('$', 2), error.Position);
        var inner = Assert.IsType<ExpressionSyntaxException>(error.InnerException);
        Assert.Equal(error.Position - 2, inner.Position);
        Assert.Equal(inner.Message, error.Message);
    }

    [Fact]
    public void Evaluate_keeps_the_expression_result_type() =>
        Assert.Equal((object)3m, ValueTemplate.Parse("${1 + 2}", C).Evaluate(Ctx()));

    [Fact]
    public void Missing_string_value_is_null() =>
        Assert.Null(ValueTemplate.Parse("${missing}", C).EvaluateString(Ctx()));

    [Fact]
    public void Non_string_assignee_throws() => Assert.Throws<ExpressionEvaluationException>(
        () => ValueTemplate.Parse("${n}", C).EvaluateString(Ctx(new() { ["n"] = 5 })));

    [Fact]
    public void Candidate_groups_from_csv() =>
        Assert.Equal<IEnumerable<string>>(["hr", "it"], ValueTemplate.Parse("hr, it", C).EvaluateStringList(Ctx()));

    [Fact]
    public void Candidate_groups_from_array_var() => Assert.Equal<IEnumerable<string>>(
        ["a", "b"],
        ValueTemplate.Parse("${groups}", C)
            .EvaluateStringList(Ctx(new() { ["groups"] = new JsonArray("a", "b") })));

    [Fact]
    public void List_items_are_trimmed_and_blank_ones_dropped()
    {
        var vars = new JsonObject
        {
            ["csv"] = " a ,, b ,  ",
            ["array"] = JsonNode.Parse("""[" a ", "", "  ", "b"]"""),
        };

        Assert.Equal<IEnumerable<string>>(["a", "b"], ValueTemplate.Parse("${csv}", C).EvaluateStringList(Ctx(vars)));
        Assert.Equal<IEnumerable<string>>(["a", "b"], ValueTemplate.Parse("${array}", C).EvaluateStringList(Ctx(vars)));
    }

    [Theory]
    [InlineData("${missing}")]
    [InlineData("")]
    public void Missing_or_empty_list_is_empty(string raw) =>
        Assert.Empty(ValueTemplate.Parse(raw, C).EvaluateStringList(Ctx()));

    [Theory]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("""{"a":"b"}""")]
    [InlineData("""["a",1]""")]
    [InlineData("""["a",null]""")]
    [InlineData("""["a",["b"]]""")]
    public void Non_string_list_throws(string json)
    {
        var vars = new JsonObject { ["v"] = JsonNode.Parse(json) };

        Assert.Throws<ExpressionEvaluationException>(
            () => ValueTemplate.Parse("${v}", C).EvaluateStringList(Ctx(vars)));
    }
}
