namespace Engine.Core.Execution;

/// <summary>The state after a command, and what the runtime must do about it, in order.</summary>
public sealed record ExecutionResult(InstanceState State, IReadOnlyList<EngineEffect> Effects)
{
    /// <summary>Whether the command did anything; a command without effects left the state as it was.</summary>
    public bool Changed => Effects.Count > 0;
}
