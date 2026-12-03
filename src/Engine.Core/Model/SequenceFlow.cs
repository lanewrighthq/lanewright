using Engine.Core.Expressions;

namespace Engine.Core.Model;

/// <summary>A directed edge between two flow nodes, optionally guarded by a condition.</summary>
public sealed record SequenceFlow(string Id, string SourceId, string TargetId, ICompiledExpression? Condition);
