using System.Text.Json.Nodes;
using Engine.Core.Execution;

namespace Engine.Runtime.Commands;

/// <summary>The variables a command brings.</summary>
/// <param name="FromHandler">
/// A handler's result, re-parsed from text and so always readable: checked after the run, which reads it first.
/// A caller's variables are checked before the run, which would fail on one it cannot read (F2).
/// </param>
internal readonly record struct CommandVariables(JsonObject? Variables, bool FromHandler);

/// <summary>
/// What the runtime needs to know of each kind of command, in one place: a new command kind is added here, and
/// nowhere else, to get the checks and the job handling it needs.
/// </summary>
internal static class CommandShape
{
    /// <summary>
    /// The variables of a command of a kind that brings variables, even when it brings none; <c>null</c> for any other
    /// kind. Only these are held to the state's size (K21).
    /// </summary>
    public static CommandVariables? VariablesOf(EngineCommand command) => command switch
    {
        StartInstance start => new(start.Variables, FromHandler: false),
        CompleteUserTask complete => new(complete.Variables, FromHandler: false),
        SetVariables set => new(set.Variables, FromHandler: false),
        CompleteJob complete => new(complete.Variables, FromHandler: true),
        _ => null,
    };

    /// <summary>The job a command consumes: its row is deleted with the command, even when it changes nothing (CONTRACT 5).</summary>
    public static Guid? ConsumedJobOf(EngineCommand command) => command switch
    {
        CompleteJob complete => complete.JobId,
        FailJob fail => fail.JobId,
        FireTimer fire => fire.JobId,
        _ => null,
    };
}
