using System.Globalization;
using System.Runtime.CompilerServices;
using Engine.Core.Expressions;

namespace Engine.Expressions;

/// <summary>Precedence-climbing (Pratt) parser. An instance parses one token list once.</summary>
internal sealed class Parser
{
    /// <summary>
    /// Limit on nested parentheses, unary operators and function arguments. The parser and the
    /// evaluator are recursive, and a .NET stack overflow cannot be caught: it kills the process.
    /// </summary>
    private const int MaxNestingDepth = 64;

    private const int NotBinary = 0;
    private const int LowestPrecedence = 1;

    private readonly List<Token> _tokens;
    private int _next;
    private int _depth;

    private Parser(List<Token> tokens) => _tokens = tokens;

    private Token Current => _tokens[_next];

    public static Node Parse(List<Token> tokens)
    {
        var parser = new Parser(tokens);
        var root = parser.ParseBinary(LowestPrecedence);
        parser.Expect(TokenKind.End, "an operator or the end of the expression");
        return root;
    }

    private static int PrecedenceOf(TokenKind kind) => kind switch
    {
        TokenKind.OrOr => 1,
        TokenKind.AndAnd => 2,
        TokenKind.EqualEqual or TokenKind.BangEqual => 3,
        TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual => 4,
        TokenKind.Plus or TokenKind.Minus => 5,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 6,
        _ => NotBinary,
    };

    private Node ParseBinary(int minimumPrecedence)
    {
        var left = ParseUnary();

        int precedence;
        while ((precedence = PrecedenceOf(Current.Kind)) >= minimumPrecedence)
        {
            left = ParseChain(left, precedence);
        }

        return left;
    }

    /// <summary>Collects every operator of one precedence level into a single flat node.</summary>
    private Node ParseChain(Node first, int precedence)
    {
        var chainOperator = Current.Kind;
        var links = new List<BinaryLink>();
        while (PrecedenceOf(Current.Kind) == precedence)
        {
            var binaryOperator = Advance();
            links.Add(new BinaryLink(binaryOperator, ParseBinary(precedence + 1)));
        }

        return chainOperator is TokenKind.OrOr or TokenKind.AndAnd
            ? new LogicalNode(chainOperator, [first, .. links.Select(link => link.Operand)])
            : new BinaryChainNode(first, links.ToArray());
    }

    private Node ParseUnary()
    {
        switch (Current.Kind)
        {
            case TokenKind.Bang:
                return new NotNode(ParseNested(Advance(), static parser => parser.ParseUnary()));
            case TokenKind.Minus:
                return new NegateNode(ParseNested(Advance(), static parser => parser.ParseUnary()));
            default:
                return ParsePrimary();
        }
    }

    private Node ParsePrimary()
    {
        var token = Advance();
        switch (token.Kind)
        {
            case TokenKind.Number:
                return new LiteralNode(ParseNumber(token));
            case TokenKind.String:
                return new LiteralNode(token.Text);
            case TokenKind.Identifier:
                return ParseIdentifier(token);
            case TokenKind.LeftParen:
                var inner = ParseNested(token, static parser => parser.ParseBinary(LowestPrecedence));
                Expect(TokenKind.RightParen, "')'");
                return inner;
            default:
                throw Unexpected(token, "a value");
        }
    }

    private Node ParseIdentifier(Token identifier) => identifier.Text switch
    {
        "true" => new LiteralNode(true),
        "false" => new LiteralNode(false),
        "null" => new LiteralNode(null),
        _ => Current.Kind == TokenKind.LeftParen ? ParseCall(identifier) : ParsePath(identifier),
    };

    private Node ParseCall(Token name)
    {
        var openParen = Advance();
        Node call = name.Text switch
        {
            "now" => new NowNode(),
            "date" => new DateNode(ParseNested(openParen, static parser => parser.ParseBinary(LowestPrecedence))),
            _ => throw new ExpressionSyntaxException($"Unknown function '{name.Text}'.", name.Position),
        };
        Expect(TokenKind.RightParen, "')'");
        return call;
    }

    private PathNode ParsePath(Token variable)
    {
        var members = new List<string>();
        while (Current.Kind == TokenKind.Dot)
        {
            Advance();
            members.Add(Expect(TokenKind.Identifier, "a member name").Text);
        }

        return new PathNode(variable.Text, members.ToArray());
    }

    private Node ParseNested(Token opener, Func<Parser, Node> parseInner)
    {
        if (++_depth > MaxNestingDepth)
        {
            throw new ExpressionSyntaxException(
                $"Expression is nested more than {MaxNestingDepth} levels deep.", opener.Position);
        }

        // The limit above assumes a normal thread stack. What a level costs depends on the platform and the JIT tier
        // (Windows x64 at tier 0 needs over 256 KB for the worst case), so a smaller stack refuses the expression.
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new ExpressionSyntaxException(
                "Expression is nested too deeply for the stack of this thread.", opener.Position);
        }

        var node = parseInner(this);
        _depth--;
        return node;
    }

    private static decimal ParseNumber(Token token) =>
        decimal.TryParse(token.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new ExpressionSyntaxException($"Number '{token.Text}' is out of range.", token.Position);

    /// <summary>Consumes the current token. Never moves past the final <see cref="TokenKind.End"/>.</summary>
    private Token Advance()
    {
        var token = Current;
        if (token.Kind != TokenKind.End)
        {
            _next++;
        }

        return token;
    }

    private Token Expect(TokenKind kind, string description) =>
        Current.Kind == kind ? Advance() : throw Unexpected(Current, description);

    private static ExpressionSyntaxException Unexpected(Token token, string expected)
    {
        var found = token.Kind == TokenKind.End ? "the end of the expression" : $"'{token.Text}'";
        return new ExpressionSyntaxException($"Expected {expected} but found {found}.", token.Position);
    }
}
