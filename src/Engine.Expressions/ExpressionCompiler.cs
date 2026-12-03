using Engine.Core.Expressions;

namespace Engine.Expressions;

/// <summary>
/// Compiles the engine's sandboxed expression language. An expression can only read the variables
/// and the clock it is given; it has no access to .NET types, IO or the host.
/// </summary>
public sealed class ExpressionCompiler : IExpressionCompiler
{
    /// <summary>
    /// The longest string, in UTF-16 characters, that an expression may build by concatenation.
    /// Strings that are only read from the variables are not limited.
    /// </summary>
    public const int MaxStringLength = 65_536;

    private const int MaxSourceLength = 4096;

    public ICompiledExpression Compile(string source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.Length > MaxSourceLength)
        {
            throw new ExpressionSyntaxException(
                $"Expression is longer than {MaxSourceLength} characters.", MaxSourceLength);
        }

        return new CompiledExpression(source, Parser.Parse(Lexer.Tokenize(source)));
    }

    private sealed class CompiledExpression(string source, Node root) : ICompiledExpression
    {
        public string Source { get; } = source;

        public object? Evaluate(EvaluationContext ctx)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            return Evaluator.Evaluate(root, ctx);
        }
    }
}
