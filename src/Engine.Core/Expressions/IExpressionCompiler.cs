using System.Text.Json.Nodes;

namespace Engine.Core.Expressions;

/// <summary>Turns expression source text into a reusable evaluator.</summary>
public interface IExpressionCompiler
{
    /// <exception cref="ExpressionSyntaxException">The source is not a valid expression.</exception>
    ICompiledExpression Compile(string source);
}

/// <summary>An immutable, thread-safe expression that is compiled once and evaluated many times.</summary>
public interface ICompiledExpression
{
    string Source { get; }

    /// <summary>
    /// Returns <c>null</c>, <see cref="bool"/>, <see cref="decimal"/>, <see cref="string"/>,
    /// <see cref="DateTimeOffset"/>, <see cref="JsonObject"/> or <see cref="JsonArray"/>.
    /// Objects and arrays are the nodes held by the context, not copies.
    /// </summary>
    /// <exception cref="ExpressionEvaluationException">The expression cannot produce a value from this context.</exception>
    object? Evaluate(EvaluationContext ctx);
}

/// <summary>The only data an expression can see.</summary>
public sealed record EvaluationContext(JsonObject Variables, DateTimeOffset Now);

public abstract class ExpressionException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <param name="message">What is wrong with the source.</param>
/// <param name="position">Zero-based character index in the source where the problem was found.</param>
public sealed class ExpressionSyntaxException(string message, int position, Exception? innerException = null)
    : ExpressionException(message, innerException)
{
    public int Position { get; } = position;
}

public sealed class ExpressionEvaluationException(string message, Exception? innerException = null)
    : ExpressionException(message, innerException);
