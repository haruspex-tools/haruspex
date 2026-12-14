using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A definition of any number but 1 of a numbered procedure (<c>CREATE PROCEDURE dbo.p;2</c>), which is never <c>dbo.p</c>: a call
/// of <c>dbo.p</c> runs number 1, and each number is created, altered and called by itself (observed:
/// <c>NumberedProcedureObservationTests</c>). It is passed over with a warning
/// (<c>docs/decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md</c>).
/// </summary>
/// <param name="Name">The name the group shares.</param>
/// <param name="Number">Its number, as written.</param>
/// <param name="At">Where it is defined.</param>
internal sealed record OtherNumber(ObjectName Name, string Number, SourceLocation At)
{
    /// <summary>The definition as one of another number, or null when it defines the procedure itself.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="file">The file it is in.</param>
    public static OtherNumber? Of(ProcedureStatementBody definition, string file) =>
        ProcedureNumber.Other(definition.ProcedureReference) is { } number
            ? new OtherNumber(SyntaxReader.Name(definition.ProcedureReference.Name), number, SyntaxReader.Span(file, definition).Start)
            : null;
}
