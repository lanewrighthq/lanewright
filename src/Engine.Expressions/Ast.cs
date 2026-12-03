namespace Engine.Expressions;

// Nodes are immutable, so one tree can be evaluated by many threads at once.
// Operator chains are flat lists rather than nested pairs: tree depth then grows only with the
// (limited) nesting level, never with expression length, which keeps recursive evaluation stack safe.

internal abstract record Node;

/// <summary>A constant: <c>null</c>, a bool, a decimal or a string.</summary>
internal sealed record LiteralNode(object? Value) : Node;

/// <summary>A variable followed by zero or more member names, such as <c>order.amount</c>.</summary>
internal sealed record PathNode(string Variable, IReadOnlyList<string> Members) : Node;

internal sealed record NowNode : Node;

internal sealed record DateNode(Node Argument) : Node;

internal sealed record NotNode(Node Operand) : Node;

internal sealed record NegateNode(Node Operand) : Node;

/// <summary>A short-circuiting <c>||</c> or <c>&amp;&amp;</c> chain.</summary>
internal sealed record LogicalNode(TokenKind Operator, IReadOnlyList<Node> Operands) : Node;

/// <summary>A left-associative chain of equality, comparison or arithmetic operators of one precedence.</summary>
internal sealed record BinaryChainNode(Node First, IReadOnlyList<BinaryLink> Links) : Node;

internal readonly record struct BinaryLink(Token Operator, Node Operand);
