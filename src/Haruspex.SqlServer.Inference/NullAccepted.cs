using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The body tests the parameter with a condition TRUE when it is NULL (<c>@x IS NULL</c>, <c>ISNULL(@x, '') = ''</c>), a test
/// that looks like a guard, and a NULL argument may still not fail the call: why, where and what happens there.
/// </summary>
/// <param name="At">The statement the NULL's path reaches.</param>
/// <param name="Detail">What happens there, in words.</param>
internal sealed record NullAccepted(SourceLocation At, string Detail) : NullArgument;
