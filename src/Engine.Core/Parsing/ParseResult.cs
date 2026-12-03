using Engine.Core.Model;

namespace Engine.Core.Parsing;

/// <summary>One reason a document cannot be deployed.</summary>
/// <param name="ElementId">
/// The element at fault, or the one that contains it; <c>null</c> if no element with an id can be named.
/// </param>
/// <param name="Code">One of <see cref="ParseErrorCodes"/>; stable, for programs to act on.</param>
/// <param name="Message">What is wrong, for the author of the process.</param>
public sealed record ParseError(string? ElementId, string Code, string Message);

/// <summary>Either a definition, or the errors that prevent one.</summary>
public sealed record ParseResult(ProcessDefinition? Definition, IReadOnlyList<ParseError> Errors)
{
    public bool Success => Definition is not null;
}

/// <summary>The values of <see cref="ParseError.Code"/>.</summary>
public static class ParseErrorCodes
{
    public const string InvalidXml = nameof(InvalidXml);
    public const string NoProcess = nameof(NoProcess);
    public const string AmbiguousProcess = nameof(AmbiguousProcess);
    public const string UnsupportedElement = nameof(UnsupportedElement);
    public const string MissingId = nameof(MissingId);
    public const string DuplicateId = nameof(DuplicateId);
    public const string MissingStartEvent = nameof(MissingStartEvent);
    public const string MultipleNoneStartEvents = nameof(MultipleNoneStartEvents);
    public const string DanglingFlow = nameof(DanglingFlow);
    public const string InvalidFlowConnection = nameof(InvalidFlowConnection);
    public const string NoOutgoingFlow = nameof(NoOutgoingFlow);
    public const string NoIncomingFlow = nameof(NoIncomingFlow);
    public const string InvalidDefaultFlow = nameof(InvalidDefaultFlow);
    public const string ConditionOnParallelGateway = nameof(ConditionOnParallelGateway);
    public const string MissingHandlerType = nameof(MissingHandlerType);
    public const string InvalidAttribute = nameof(InvalidAttribute);
    public const string InvalidExpression = nameof(InvalidExpression);
    public const string InvalidTimer = nameof(InvalidTimer);
    public const string InvalidBoundaryAttachment = nameof(InvalidBoundaryAttachment);
    public const string TooManyErrors = nameof(TooManyErrors);
}
