using System.Text.RegularExpressions;

namespace Engine.LoadTests.Database;

/// <summary>The one way the tool looks at the text of a statement: on one line, with the white space collapsed.</summary>
internal static partial class QueryText
{
    public static string OneLine(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return Spaces().Replace(query, " ").Trim();
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
