using System.Globalization;
using System.Xml.Linq;
using Engine.Core.Expressions;
using Engine.Core.Model;
using Engine.Core.Timers;

namespace Engine.Core.Parsing;

/// <summary>
/// Turns attribute and element text into model values, reporting what cannot be read. Whitespace around
/// a value never means anything (a modeler may indent element text), so it is trimmed. Positions in
/// errors are nevertheless counted in the text as written.
/// </summary>
internal sealed class ValueReader(IExpressionCompiler compiler, ICollection<ParseError> errors)
{
    /// <summary>Returns the text of an <c>ext:</c> attribute; a blank one counts as absent.</summary>
    public static string? ExtensionText(XElement element, string name)
    {
        var text = element.Attribute(BpmnNamespaces.Extension + name)?.Value.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public ValueTemplate? ReadTemplate(XElement element, string name, string elementId)
    {
        if (ExtensionText(element, name) is not { } text)
        {
            return null;
        }

        try
        {
            return ValueTemplate.Parse(text, compiler);
        }
        catch (ExpressionSyntaxException exception)
        {
            var written = element.Attribute(BpmnNamespaces.Extension + name)!.Value;
            ReportSyntaxError(elementId, $"'ext:{name}'", written, exception);
            return null;
        }
    }

    public int ReadRetries(XElement element, string elementId)
    {
        if (ExtensionText(element, "retries") is not { } text)
        {
            return ServiceTask.DefaultRetries;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var retries)
            && retries is >= ServiceTask.MinRetries and <= ServiceTask.MaxRetries)
        {
            return retries;
        }

        Report(
            elementId,
            ParseErrorCodes.InvalidAttribute,
            $"'ext:retries' must be a whole number from {ServiceTask.MinRetries} to {ServiceTask.MaxRetries}: how often the runtime tries the job before it fails it.");
        return ServiceTask.DefaultRetries;
    }

    public bool ReadBoolean(XElement element, string name, bool defaultValue, string elementId)
    {
        switch (element.Attribute(name)?.Value.Trim())
        {
            case null:
                return defaultValue;
            case "true" or "1":
                return true;
            case "false" or "0":
                return false;
            default:
                Report(elementId, ParseErrorCodes.InvalidAttribute, $"'{name}' must be 'true' or 'false'.");
                return defaultValue;
        }
    }

    /// <summary>A condition is an expression, written with or without <c>${...}</c> around it.</summary>
    public ICompiledExpression? ReadCondition(XElement condition, string flowId)
    {
        // XElement.Value would join the text around and inside a child element into one expression.
        if (condition.HasElements)
        {
            Report(flowId, ParseErrorCodes.InvalidExpression, "The condition must be text, without elements in it.");
            return null;
        }

        var text = condition.Value.Trim();
        try
        {
            // Without the placeholder the whole text is the expression, which may itself contain "${" in a string.
            return ValueTemplate.IsWholePlaceholder(text)
                ? ValueTemplate.Parse(text, compiler).Expression
                : compiler.Compile(text);
        }
        catch (ExpressionSyntaxException exception)
        {
            ReportSyntaxError(flowId, "The condition", condition.Value, exception);
            return null;
        }
    }

    public TimerSpec? ReadTimer(XElement timerDefinition, string elementId)
    {
        var values = timerDefinition.Elements().Where(child => TimerKindOf(child) is not null).ToList();
        if (values is not [var value])
        {
            Report(
                elementId,
                ParseErrorCodes.InvalidTimer,
                "A timer needs exactly one of 'timeDuration', 'timeDate' and 'timeCycle'.");
            return null;
        }

        var source = $"'{value.Name.LocalName}'";
        if (value.HasElements)
        {
            Report(elementId, ParseErrorCodes.InvalidTimer, $"{source} must be text, without elements in it.");
            return null;
        }

        try
        {
            return TimerSpec.Create(TimerKindOf(value)!.Value, value.Value.Trim(), compiler);
        }
        catch (FormatException exception)
        {
            Report(elementId, ParseErrorCodes.InvalidTimer, $"{source} is not valid: {exception.Message}");
        }
        catch (ExpressionSyntaxException exception)
        {
            ReportSyntaxError(elementId, source, value.Value, exception);
        }

        return null;
    }

    private static TimerKind? TimerKindOf(XElement element) =>
        element.Name.Namespace != BpmnNamespaces.Model
            ? null
            : element.Name.LocalName switch
            {
                "timeDuration" => TimerKind.Duration,
                "timeDate" => TimerKind.Date,
                "timeCycle" => TimerKind.Cycle,
                _ => null,
            };

    // The compiler saw the trimmed text, so what was trimmed from the start is added back.
    private void ReportSyntaxError(
        string elementId, string source, string written, ExpressionSyntaxException exception)
    {
        var position = exception.Position + (written.Length - written.AsSpan().TrimStart().Length);
        Report(
            elementId,
            ParseErrorCodes.InvalidExpression,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{source} is not a valid expression (position {position}): {exception.Message}"));
    }

    private void Report(string elementId, string code, string message) =>
        errors.Add(new ParseError(elementId, code, message));
}
