using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Expressions;
using Engine.Core.Timers;

namespace Engine.Expressions;

/// <summary>
/// Stateless tree-walking evaluator. Every value it produces is <c>null</c>, a bool, a decimal,
/// a string, a <see cref="DateTimeOffset"/>, a <see cref="JsonObject"/> or a <see cref="JsonArray"/>.
/// </summary>
internal static class Evaluator
{
    public static object? Evaluate(Node node, EvaluationContext ctx)
    {
        // The parser bounds the depth, but how much stack a level takes depends on the platform and the JIT tier.
        // A thread too small for the bound gets an incident here instead of a stack overflow, which kills the process.
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new ExpressionEvaluationException("The expression is nested too deeply for the stack of this thread.");
        }

        return node switch
        {
            LiteralNode literal => literal.Value,
            PathNode path => ReadPath(path, ctx.Variables),
            NowNode => ctx.Now,
            DateNode date => ParseDate(Evaluate(date.Argument, ctx)),
            NotNode not => !ToBoolean(Evaluate(not.Operand, ctx), "!"),
            NegateNode negate => Negate(Evaluate(negate.Operand, ctx)),
            LogicalNode logical => EvaluateLogical(logical, ctx),
            BinaryChainNode chain => EvaluateChain(chain, ctx),
            _ => throw new UnreachableException($"Unhandled node {node.GetType().Name}."),
        };
    }

    private static object? ReadPath(PathNode path, JsonObject variables)
    {
        variables.TryGetPropertyValue(path.Variable, out var current);
        foreach (var member in path.Members)
        {
            // A member of anything that is not an object is missing, and missing reads as null.
            current = FromJson(current) is JsonObject parent && parent.TryGetPropertyValue(member, out var child)
                ? child
                : null;
        }

        return FromJson(current);
    }

    private static object? FromJson(JsonNode? node) => node switch
    {
        JsonValue value => FromJsonValue(value),
        _ => node,
    };

    // A JsonValue is backed either by parsed JSON or by a CLR object assigned in code, and
    // TryGetValue behaves differently for the two. Its kind and JSON text are the same for both.
    private static object? FromJsonValue(JsonValue value)
    {
        try
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => ToDecimal(value),
                JsonValueKind.String => value.TryGetValue(out string? text) ? text : Reparse(value)!.GetValue<string>(),
                _ => FromJson(Reparse(value)),
            };
        }
        catch (ArgumentException)
        {
            // NaN and infinity have no JSON representation, so serializing them throws.
            throw new ExpressionEvaluationException("A variable holds a value that is not valid JSON.");
        }
    }

    private static JsonNode? Reparse(JsonValue value) => JsonNode.Parse(value.ToJsonString());

    private static decimal ToDecimal(JsonValue value)
    {
        if (value.TryGetValue(out decimal number))
        {
            return number;
        }

        // The JSON text is culture independent and keeps the shortest form of a double (0.1 stays 0.1).
        return decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            ? number
            : throw new ExpressionEvaluationException("A number is outside the supported decimal range.");
    }

    private static DateTimeOffset ParseDate(object? value)
    {
        if (value is not string text)
        {
            throw new ExpressionEvaluationException($"date() needs a string, not {TypeName(value)}.");
        }

        return IsoDateTime.TryParse(text, out var date)
            ? date
            : throw new ExpressionEvaluationException("date() received text that is not an ISO 8601 date.");
    }

    private static bool ToBoolean(object? value, string operatorText) =>
        value is bool boolean
            ? boolean
            : throw new ExpressionEvaluationException(
                $"Operator '{operatorText}' needs a boolean, not {TypeName(value)}.");

    private static decimal Negate(object? value) =>
        value is decimal number
            ? -number
            : throw new ExpressionEvaluationException($"Operator '-' needs a number, not {TypeName(value)}.");

    private static bool EvaluateLogical(LogicalNode node, EvaluationContext ctx)
    {
        var isOr = node.Operator == TokenKind.OrOr;
        var operatorText = isOr ? "||" : "&&";

        foreach (var operand in node.Operands)
        {
            // true decides an "or" chain, false decides an "and" chain; later operands are skipped.
            if (ToBoolean(Evaluate(operand, ctx), operatorText) == isOr)
            {
                return isOr;
            }
        }

        return !isOr;
    }

    private static object? EvaluateChain(BinaryChainNode chain, EvaluationContext ctx)
    {
        var result = Evaluate(chain.First, ctx);
        for (var i = 0; i < chain.Links.Count; i++)
        {
            var link = chain.Links[i];
            var operand = Evaluate(link.Operand, ctx);

            if (link.Operator.Kind == TokenKind.Plus && result is string head && operand is string next)
            {
                return Concatenate(head, next, chain.Links, i + 1, ctx);
            }

            result = Apply(link.Operator, result, operand);
        }

        return result;
    }

    /// <summary>
    /// Finishes a chain whose value has become a string, after which only <c>+</c> with another string
    /// is valid. The parts are joined once, so the cost grows linearly with the result (joining at each
    /// <c>+</c> would be quadratic), and a result over the limit is rejected before it is allocated.
    /// </summary>
    private static string Concatenate(
        string first, string second, IReadOnlyList<BinaryLink> links, int nextLink, EvaluationContext ctx)
    {
        var parts = new List<string>();
        var length = 0;
        Add(first);
        Add(second);

        for (var i = nextLink; i < links.Count; i++)
        {
            var link = links[i];
            var operand = Evaluate(link.Operand, ctx);
            Add(link.Operator.Kind == TokenKind.Plus && operand is string text
                ? text
                : throw TypeMismatch(link.Operator, first, operand));
        }

        return string.Concat(parts);

        void Add(string part)
        {
            // Compared with the room left, so the running length cannot overflow.
            if (part.Length > ExpressionCompiler.MaxStringLength - length)
            {
                throw new ExpressionEvaluationException(
                    $"Concatenation is longer than {ExpressionCompiler.MaxStringLength} characters.");
            }

            length += part.Length;
            parts.Add(part);
        }
    }

    private static object Apply(Token binaryOperator, object? left, object? right) => binaryOperator.Kind switch
    {
        TokenKind.EqualEqual => AreEqual(left, right),
        TokenKind.BangEqual => !AreEqual(left, right),
        TokenKind.Less => Compare(binaryOperator, left, right) < 0,
        TokenKind.LessEqual => Compare(binaryOperator, left, right) <= 0,
        TokenKind.Greater => Compare(binaryOperator, left, right) > 0,
        TokenKind.GreaterEqual => Compare(binaryOperator, left, right) >= 0,
        _ => Calculate(binaryOperator, left, right),
    };

    private static bool AreEqual(object? left, object? right) =>
        left is JsonNode leftNode && right is JsonNode rightNode
            ? AreStructurallyEqual(leftNode, rightNode)
            : Equals(left, right);

    // Iterative on purpose: variables may be nested deeper than the call stack can follow.
    private static bool AreStructurallyEqual(JsonNode left, JsonNode right)
    {
        var pending = new Stack<(JsonNode? Left, JsonNode? Right)>();
        pending.Push((left, right));

        while (pending.TryPop(out var pair))
        {
            var matches = (FromJson(pair.Left), FromJson(pair.Right)) switch
            {
                (JsonObject a, JsonObject b) => TryPairMembers(a, b, pending),
                (JsonArray a, JsonArray b) => TryPairItems(a, b, pending),
                var (a, b) => Equals(a, b),
            };

            if (!matches)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Queues same-named members for comparison; false if the two sets of names differ.</summary>
    private static bool TryPairMembers(JsonObject left, JsonObject right, Stack<(JsonNode?, JsonNode?)> pending)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (name, child) in left)
        {
            if (!right.TryGetPropertyValue(name, out var otherChild))
            {
                return false;
            }

            pending.Push((child, otherChild));
        }

        return true;
    }

    /// <summary>Queues items by index for comparison; false if the lengths differ.</summary>
    private static bool TryPairItems(JsonArray left, JsonArray right, Stack<(JsonNode?, JsonNode?)> pending)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            pending.Push((left[i], right[i]));
        }

        return true;
    }

    private static int Compare(Token binaryOperator, object? left, object? right) => (left, right) switch
    {
        (decimal a, decimal b) => a.CompareTo(b),
        (string a, string b) => string.CompareOrdinal(a, b),
        (DateTimeOffset a, DateTimeOffset b) => a.CompareTo(b),
        _ => throw TypeMismatch(binaryOperator, left, right),
    };

    private static decimal Calculate(Token binaryOperator, object? left, object? right)
    {
        if (left is not decimal a || right is not decimal b)
        {
            throw TypeMismatch(binaryOperator, left, right);
        }

        try
        {
            return binaryOperator.Kind switch
            {
                TokenKind.Plus => a + b,
                TokenKind.Minus => a - b,
                TokenKind.Star => a * b,
                TokenKind.Slash => a / b,
                TokenKind.Percent => a % b,
                _ => throw new UnreachableException($"'{binaryOperator.Text}' is not an arithmetic operator."),
            };
        }
        catch (DivideByZeroException)
        {
            throw new ExpressionEvaluationException("Division by zero.");
        }
        catch (OverflowException)
        {
            throw new ExpressionEvaluationException($"Operator '{binaryOperator.Text}' overflowed the decimal range.");
        }
    }

    private static ExpressionEvaluationException TypeMismatch(Token binaryOperator, object? left, object? right) =>
        new($"Operator '{binaryOperator.Text}' cannot be applied to {TypeName(left)} and {TypeName(right)}.");

    private static string TypeName(object? value) => value switch
    {
        null => "null",
        bool => "a boolean",
        decimal => "a number",
        string => "a string",
        DateTimeOffset => "a date",
        JsonArray => "an array",
        _ => "an object",
    };
}
