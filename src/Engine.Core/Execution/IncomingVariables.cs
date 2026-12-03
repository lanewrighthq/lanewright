using System.Text.Json.Nodes;

namespace Engine.Core.Execution;

/// <summary>
/// Checks the variables a command brings in from outside, once, before anything runs: a value that the state
/// could not hold or store must be refused here, not fail a later command.
/// </summary>
internal static class IncomingVariables
{
    /// <summary>
    /// Walks the variables iteratively (so depth costs no stack), which also makes parsed objects read their
    /// keys.
    /// </summary>
    /// <exception cref="ExecutionException">
    /// <see cref="ExecutionErrorCode.InvalidVariables"/>: a duplicate key, a number that is not finite, or nesting
    /// deeper than <see cref="ProcessExecutor.MaxVariableDepth"/>; the message names the JSON path.
    /// </exception>
    public static void Validate(JsonObject? variables)
    {
        if (variables is null)
        {
            return;
        }

        var pending = new Stack<(JsonNode Node, string Path, int Depth)>();
        pending.Push((variables, "$", 1));
        while (pending.TryPop(out var item))
        {
            switch (item.Node)
            {
                case JsonObject obj:
                    CheckDepth(item.Path, item.Depth);
                    foreach (var (name, child) in Members(obj, item.Path))
                    {
                        if (child is not null)
                        {
                            pending.Push((child, $"{item.Path}.{name}", item.Depth + 1));
                        }
                    }

                    break;
                case JsonArray array:
                    CheckDepth(item.Path, item.Depth);
                    for (var i = 0; i < array.Count; i++)
                    {
                        if (array[i] is { } child)
                        {
                            pending.Push((child, $"{item.Path}[{i}]", item.Depth + 1));
                        }
                    }

                    break;
                case JsonValue value:
                    CheckNumber(value, item.Path);
                    break;
            }
        }
    }

    // A parsed object reads its members on first use, and a duplicate key fails right then.
    private static List<KeyValuePair<string, JsonNode?>> Members(JsonObject obj, string path)
    {
        try
        {
            return [.. obj];
        }
        catch (ArgumentException exception)
        {
            throw Invalid(path, "has a duplicate key", exception);
        }
    }

    private static void CheckDepth(string path, int depth)
    {
        if (depth > ProcessExecutor.MaxVariableDepth)
        {
            throw Invalid(path, $"nests deeper than {ProcessExecutor.MaxVariableDepth} levels", null);
        }
    }

    private static void CheckNumber(JsonValue value, string path)
    {
        var finite = (!value.TryGetValue(out double d) || double.IsFinite(d))
            && (!value.TryGetValue(out float f) || float.IsFinite(f));
        if (!finite)
        {
            throw Invalid(path, "is not a finite number", null);
        }
    }

    private static ExecutionException Invalid(string path, string problem, Exception? cause) =>
        new(ExecutionErrorCode.InvalidVariables, $"The variable at '{path}' {problem}.", cause);
}
