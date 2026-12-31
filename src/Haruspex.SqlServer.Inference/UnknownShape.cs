using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>A shape haruspex doesn't know, and why.</summary>
/// <remarks>
/// A value of one may be text that SQL Server writes into JSON as it is, unless one of its two marks says otherwise (<see cref="Typer"/>,
/// "Text written raw into JSON"; decision 0249). A rule that forgets to say leaves both false, which claims less. They are of a value,
/// so nothing reads them of a shape inside JSON.
/// </remarks>
internal sealed record UnknownShape(IrUnknownReason Reason, string Detail, SourceLocation At) : Shape
{
    /// <summary>Whether the value is surely no JSON to SQL Server, which then writes it into JSON as a scalar, escaped.</summary>
    public bool IsNeverRaw { get; init; }

    /// <summary>Whether the value, though its content isn't known, is surely a JSON document or NULL.</summary>
    public bool IsSurelyJson { get; init; }

    /// <summary>Whether it is a document that isn't known to be JSON, so that its reason already says what to write instead.</summary>
    public bool IsWrittenRaw { get; init; }

    /// <summary>
    /// The system CLR type it is of, whose methods are known (<see cref="TypeMethods.Of"/>); null for any other. It is of the value of that type itself, and not of what an expression
    /// makes of it, which gives the same shape as its reason (<see cref="Value.AsOperand"/>).
    /// </summary>
    public string? ClrType { get; init; }

    /// <summary>Whether <c>FOR JSON</c> may refuse the value for the CLR type it is of (<see cref="ClrMethodReads.MayBeRefused"/>). As <see cref="ClrType"/>, it is of the value itself.</summary>
    public bool MayBeRefused { get; init; }
}
