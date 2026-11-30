using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>A statement that ends a path a NULL argument takes with an error the caller is handed.</summary>
/// <param name="At">Where it is.</param>
/// <param name="Error">The statement and its error, in words: <c>THROW 50001</c>, <c>RAISERROR severity 16</c>, <c>an error the IF's condition may raise</c>.</param>
internal sealed record NullError(SourceLocation At, string Error);
