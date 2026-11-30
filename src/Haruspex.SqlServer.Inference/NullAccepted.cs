using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>Why a NULL argument may not fail the call: where, and what happens there.</summary>
/// <param name="At">The statement the NULL's path reaches.</param>
/// <param name="Detail">What happens there, in words.</param>
internal sealed record NullAccepted(SourceLocation At, string Detail);
