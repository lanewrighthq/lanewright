using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core.Execution;

namespace Engine.Runtime.Commands;

/// <summary>
/// Text PostgreSQL can store. <c>text</c> and <c>jsonb</c> refuse U+0000, and UTF-8 has no form for half of a
/// surrogate pair, so a string that holds either would fail the whole commit.
/// </summary>
public static class StorableText
{
    private const char Replacement = '�';

    /// <summary>Whether the text has no U+0000 and every surrogate in it is half of a pair.</summary>
    public static bool IsStorable(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.AsSpan().IndexOf('\0') < 0 && FirstLoneSurrogate(text) < 0;
    }

    /// <summary>The text with each U+0000 and each lone surrogate replaced by U+FFFD.</summary>
    internal static string Sanitize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsStorable(text))
        {
            return text;
        }

        return string.Create(text.Length, text, static (chars, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                if (char.IsHighSurrogate(c) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
                {
                    chars[i] = c;
                    chars[i + 1] = source[i + 1];
                    i++;
                }
                else
                {
                    chars[i] = c == '\0' || char.IsSurrogate(c) ? Replacement : c;
                }
            }
        });
    }

    /// <summary>Checks every member name and string value of the variables, however deep.</summary>
    /// <exception cref="ExecutionException">
    /// <see cref="ExecutionErrorCode.InvalidVariables"/>: a name or a string that cannot be stored, or one that cannot be
    /// read at all (a duplicate key, or text that is not valid UTF-16); the message names the JSON path.
    /// </exception>
    internal static void EnsureVariables(JsonObject? variables)
    {
        if (variables is null)
        {
            return;
        }

        // Iterative, so that depth costs no stack; the core limits the depth of what it accepts.
        var pending = new Stack<(JsonNode Node, string Path)>();
        pending.Push((variables, "$"));
        while (pending.TryPop(out var item))
        {
            switch (item.Node)
            {
                case JsonObject obj:
                    foreach (var (name, child) in Members(obj, item.Path))
                    {
                        if (!IsStorable(name))
                        {
                            throw Invalid(item.Path, "has a member name that cannot be stored", null);
                        }

                        if (child is not null)
                        {
                            pending.Push((child, $"{item.Path}.{name}"));
                        }
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (array[i] is { } child)
                        {
                            pending.Push((child, $"{item.Path}[{i}]"));
                        }
                    }

                    break;
                case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                    CheckString(value, item.Path);
                    break;
            }
        }
    }

    // A parsed object reads its members on first use: a duplicate key or an unreadable name fails right then.
    private static List<KeyValuePair<string, JsonNode?>> Members(JsonObject obj, string path)
    {
        try
        {
            return [.. obj];
        }
        catch (ArgumentException duplicate)
        {
            throw Invalid(path, "has a duplicate key", duplicate);
        }
        catch (InvalidOperationException unreadable)
        {
            throw Invalid(path, "has a member name that is not valid text", unreadable);
        }
    }

    private static void CheckString(JsonValue value, string path)
    {
        string text;
        try
        {
            text = value.GetValue<string>();
        }
        catch (InvalidOperationException unreadable)
        {
            throw Invalid(path, "is not valid text", unreadable);
        }

        if (!IsStorable(text))
        {
            throw Invalid(path, "holds a character that cannot be stored (U+0000 or half of a surrogate pair)", null);
        }
    }

    // The index of the first surrogate that is not half of a pair, or -1.
    private static int FirstLoneSurrogate(ReadOnlySpan<char> text)
    {
        var start = text.IndexOfAnyInRange('\uD800', '\uDFFF');
        if (start < 0)
        {
            return -1;
        }

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                return i;
            }
        }

        return -1;
    }

    private static ExecutionException Invalid(string path, string problem, Exception? cause) =>
        new(ExecutionErrorCode.InvalidVariables, $"The variable at '{path}' {problem}.", cause);
}
