namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A NULL argument may not fail the call, and nothing is said of why: the body never tests the parameter with a condition TRUE
/// when it is NULL, so a reason for accepting it isn't worth recording; or the walk found neither an error nor a path that
/// succeeds. Either way a caller may send NULL.
/// </summary>
internal sealed record NullUntested : NullArgument;
