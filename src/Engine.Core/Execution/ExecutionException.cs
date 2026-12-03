namespace Engine.Core.Execution;

public enum ExecutionErrorCode
{
    /// <summary>The instance has ended.</summary>
    InstanceNotActive,

    /// <summary>A start command was given a state: the instance exists.</summary>
    InstanceAlreadyStarted,

    /// <summary>No open user task of the instance has this id.</summary>
    TaskNotFound,

    /// <summary>No open incident of the instance has this id.</summary>
    IncidentNotFound,

    /// <summary>The start event is not one of the process, or the process has no none start event.</summary>
    UnknownStartEvent,

    /// <summary>
    /// The variables of the command have a duplicate key, a number that is not finite, or nest deeper than
    /// <see cref="ProcessExecutor.MaxVariableDepth"/>.
    /// </summary>
    InvalidVariables,
}

/// <summary>The command cannot be applied to this instance; the state is unchanged.</summary>
public sealed class ExecutionException(ExecutionErrorCode code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public ExecutionErrorCode Code { get; } = code;
}
