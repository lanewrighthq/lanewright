using System.Text;
using Engine.Core.Expressions;

namespace Engine.Expressions;

internal enum TokenKind
{
    Number,
    String,
    Identifier,
    OrOr,
    AndAnd,
    EqualEqual,
    BangEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    Bang,
    Dot,
    LeftParen,
    RightParen,
    End,
}

/// <param name="Kind">The token category.</param>
/// <param name="Text">The source text of the token; for strings, the unescaped value.</param>
/// <param name="Position">Zero-based index of the first character in the source.</param>
internal readonly record struct Token(TokenKind Kind, string Text, int Position);

internal static class Lexer
{
    /// <summary>Splits the source into tokens. The last token is always <see cref="TokenKind.End"/>.</summary>
    public static List<Token> Tokenize(string source)
    {
        var tokens = new List<Token>();
        var index = 0;

        while (index < source.Length)
        {
            var current = source[index];
            if (char.IsWhiteSpace(current))
            {
                index++;
            }
            else if (char.IsAsciiDigit(current))
            {
                tokens.Add(ReadNumber(source, ref index));
            }
            else if (IsIdentifierStart(current))
            {
                tokens.Add(ReadIdentifier(source, ref index));
            }
            else if (current is '"' or '\'')
            {
                tokens.Add(ReadString(source, ref index));
            }
            else
            {
                tokens.Add(ReadSymbol(source, ref index));
            }
        }

        tokens.Add(new Token(TokenKind.End, string.Empty, source.Length));
        return tokens;
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static Token ReadNumber(string source, ref int index)
    {
        var start = index;
        SkipDigits(source, ref index);

        // A dot belongs to the number only when a digit follows it.
        if (index + 1 < source.Length && source[index] == '.' && char.IsAsciiDigit(source[index + 1]))
        {
            index++;
            SkipDigits(source, ref index);
        }

        return new Token(TokenKind.Number, source[start..index], start);
    }

    private static void SkipDigits(string source, ref int index)
    {
        while (index < source.Length && char.IsAsciiDigit(source[index]))
        {
            index++;
        }
    }

    private static Token ReadIdentifier(string source, ref int index)
    {
        var start = index;
        while (index < source.Length && IsIdentifierPart(source[index]))
        {
            index++;
        }

        return new Token(TokenKind.Identifier, source[start..index], start);
    }

    private static Token ReadString(string source, ref int index)
    {
        var start = index;
        var quote = source[index++];
        var value = new StringBuilder();

        while (index < source.Length)
        {
            var current = source[index];
            if (current == quote)
            {
                index++;
                return new Token(TokenKind.String, value.ToString(), start);
            }

            if (current == '\\' && index + 1 < source.Length)
            {
                value.Append(Unescape(source[index + 1], index));
                index += 2;
            }
            else
            {
                value.Append(current);
                index++;
            }
        }

        throw new ExpressionSyntaxException("Unterminated string.", start);
    }

    private static char Unescape(char escaped, int position) => escaped switch
    {
        '"' or '\'' or '\\' => escaped,
        'n' => '\n',
        _ => throw new ExpressionSyntaxException($"Unknown escape sequence '\\{escaped}'.", position),
    };

    private static Token ReadSymbol(string source, ref int index)
    {
        var start = index;
        var next = index + 1 < source.Length ? source[index + 1] : '\0';

        var (kind, length) = (source[index], next) switch
        {
            ('|', '|') => (TokenKind.OrOr, 2),
            ('&', '&') => (TokenKind.AndAnd, 2),
            ('=', '=') => (TokenKind.EqualEqual, 2),
            ('!', '=') => (TokenKind.BangEqual, 2),
            ('<', '=') => (TokenKind.LessEqual, 2),
            ('>', '=') => (TokenKind.GreaterEqual, 2),
            ('<', _) => (TokenKind.Less, 1),
            ('>', _) => (TokenKind.Greater, 1),
            ('!', _) => (TokenKind.Bang, 1),
            ('+', _) => (TokenKind.Plus, 1),
            ('-', _) => (TokenKind.Minus, 1),
            ('*', _) => (TokenKind.Star, 1),
            ('/', _) => (TokenKind.Slash, 1),
            ('%', _) => (TokenKind.Percent, 1),
            ('.', _) => (TokenKind.Dot, 1),
            ('(', _) => (TokenKind.LeftParen, 1),
            (')', _) => (TokenKind.RightParen, 1),
            _ => throw new ExpressionSyntaxException($"Unexpected character '{source[start]}'.", start),
        };

        index += length;
        return new Token(kind, source.Substring(start, length), start);
    }
}
