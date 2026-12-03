using System.Collections.ObjectModel;
using System.Globalization;

namespace Engine.Core.Parsing;

/// <summary>
/// Collects the errors of one document and keeps no more than <see cref="BpmnParser.MaxReportedErrors"/> of them:
/// the number of errors grows with the size of the document, and so would the memory they take. What does not
/// fit is dropped, and <see cref="ToResult"/> says that.
/// </summary>
internal sealed class ParseErrorList : Collection<ParseError>
{
    private bool _full;

    protected override void InsertItem(int index, ParseError item)
    {
        if (Count >= BpmnParser.MaxReportedErrors)
        {
            _full = true;
            return;
        }

        base.InsertItem(index, item);
    }

    /// <summary>The errors, and one last one if some were dropped.</summary>
    public IReadOnlyList<ParseError> ToResult() => _full
        ? [.. this, new ParseError(
            null,
            ParseErrorCodes.TooManyErrors,
            string.Create(
                CultureInfo.InvariantCulture,
                $"More errors were found; only the first {BpmnParser.MaxReportedErrors} are listed."))]
        : [.. this];
}
