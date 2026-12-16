namespace Haruspex.Ir;

/// <summary>
/// The names a value set's match has in the file (<c>match</c>): the vocabulary the cases of <see cref="IrValueMatch"/> are written
/// and read by. A canonical match is more than its name, since it carries its fold, so the reader reads the name and then builds the
/// case.
/// </summary>
public enum IrValueMatchName
{
    /// <summary><c>exact</c>: <see cref="IrExactMatch"/>.</summary>
    Exact,

    /// <summary><c>collation</c>: <see cref="IrCollationMatch"/>.</summary>
    Collation,

    /// <summary><c>padded</c>: <see cref="IrPaddedMatch"/>.</summary>
    Padded,

    /// <summary><c>canonical</c>: <see cref="IrCanonicalMatch"/>, with the fold its <c>fold</c> names.</summary>
    Canonical,
}
