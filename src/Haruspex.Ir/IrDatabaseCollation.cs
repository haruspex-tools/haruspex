namespace Haruspex.Ir;

/// <summary>
/// Whether anything a document says a caller sends is held in the database's default collation (<see cref="IrSource.Collation"/>), whose code page
/// decides which characters a <c>char</c> or <c>varchar</c> keeps. Whatever writes a document gives the collation only where it is, and whatever
/// compares two asks about it only there, so both ask here: a comparison that needs it elsewhere widens this.
/// Why: docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
/// </summary>
/// <remarks>
/// A table type's column isn't asked about: it gives its own collation, the database's where it writes none (<see cref="IrTableColumn.Collation"/>).
/// </remarks>
public static class IrDatabaseCollation
{
    /// <summary>
    /// Whether a parameter of <paramref name="document"/> is a <c>char</c> or <c>varchar</c>, or a key of a parameter's inferred JSON is read as one by a
    /// column that writes no collation of its own.
    /// </summary>
    /// <param name="document">The document.</param>
    public static bool IsNeeded(IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Objects.Any(o => o.Parameters.Any(IsHeldInIt)) || document.Types.Any(t => t.Value.Fields.Any(f => f.Reads.Any(IsHeldInIt)));
    }

    /// <summary>Whether a parameter's text is held in the database's collation, which no parameter can write another for.</summary>
    /// <param name="parameter">The parameter.</param>
    public static bool IsHeldInIt(IrParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return parameter.Type is IrScalar scalar && IrSqlTypes.InCodePage(scalar) == true;
    }

    /// <summary>Whether what a read of a key gives is held in the database's collation.</summary>
    /// <param name="read">The read.</param>
    public static bool IsHeldInIt(IrKeyRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read is { Type: { } type, Collation: null } && IrSqlTypes.InCodePage(type) == true;
    }
}
