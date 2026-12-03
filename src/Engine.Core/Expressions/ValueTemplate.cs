using System.Text.Json.Nodes;

namespace Engine.Core.Expressions;

/// <summary>
/// A configured value that is either literal text or, when the whole of it is written as
/// <c>${...}</c>, an expression. Text with <c>${</c> anywhere else is refused: it would otherwise be taken as
/// literal text that was meant to be an expression.
/// </summary>
public sealed class ValueTemplate
{
    private const string Prefix = "${";
    private const char Suffix = '}';

    private readonly string _raw;

    private ValueTemplate(string raw, ICompiledExpression? expression)
    {
        _raw = raw;
        Expression = expression;
    }

    public bool IsExpression => Expression is not null;

    /// <summary>The compiled body of the placeholder; <c>null</c> for literal text.</summary>
    internal ICompiledExpression? Expression { get; }

    /// <exception cref="ExpressionSyntaxException">
    /// The text between <c>${</c> and the final <c>}</c> is not a valid expression, or the text has <c>${</c>
    /// but is not one whole placeholder. The position is an index in <paramref name="raw"/>.
    /// </exception>
    public static ValueTemplate Parse(string raw, IExpressionCompiler compiler)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(compiler);

        if (IsWholePlaceholder(raw))
        {
            return new ValueTemplate(raw, CompileBody(raw, compiler));
        }

        var placeholder = raw.IndexOf(Prefix, StringComparison.Ordinal);
        return placeholder < 0
            ? new ValueTemplate(raw, null)
            : throw new ExpressionSyntaxException(
                "An expression must be the whole value, written ${...}; it cannot be part of a text.", placeholder);
    }

    /// <summary>Whether the whole text is written as one <c>${...}</c>.</summary>
    internal static bool IsWholePlaceholder(string raw) =>
        raw.StartsWith(Prefix, StringComparison.Ordinal) && raw.EndsWith(Suffix);

    /// <summary>Returns the literal text, or the value of the expression.</summary>
    /// <exception cref="ExpressionEvaluationException">The expression cannot produce a value from this context.</exception>
    public object? Evaluate(EvaluationContext ctx) => Expression is null ? _raw : Expression.Evaluate(ctx);

    /// <exception cref="ExpressionEvaluationException">The value is neither text nor null.</exception>
    public string? EvaluateString(EvaluationContext ctx) => Evaluate(ctx) switch
    {
        null => null,
        string text => text,
        _ => throw new ExpressionEvaluationException("The value must be a string."),
    };

    /// <summary>
    /// Reads comma separated text or an array of strings. Items are trimmed and blank ones are dropped;
    /// null is an empty list.
    /// </summary>
    /// <exception cref="ExpressionEvaluationException">The value is something else.</exception>
    public IReadOnlyList<string> EvaluateStringList(EvaluationContext ctx) => Evaluate(ctx) switch
    {
        null => [],
        string text => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        JsonArray array => ReadItems(array),
        _ => throw NotAStringList(),
    };

    private static ICompiledExpression CompileBody(string raw, IExpressionCompiler compiler)
    {
        try
        {
            return compiler.Compile(raw[Prefix.Length..^1]);
        }
        catch (ExpressionSyntaxException exception)
        {
            // The compiler counts from the start of the body; the author sees the whole value.
            throw new ExpressionSyntaxException(exception.Message, exception.Position + Prefix.Length, exception);
        }
    }

    private static List<string> ReadItems(JsonArray array)
    {
        var items = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue(out string? text))
            {
                throw NotAStringList();
            }

            var item = text.Trim();
            if (item.Length > 0)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private static ExpressionEvaluationException NotAStringList() =>
        new("The value must be comma separated text or an array of strings.");
}
