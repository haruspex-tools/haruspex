namespace Haruspex.Ir;

/// <summary>
/// Every value has the canonical form of one of the items (0.20), under <see cref="Fold"/>: the database's comparison may let case,
/// accents, width, ignorable characters and trailing spaces differ, and every value it lets through folds, by the canonical form the
/// IR README defines, to the same string as an item does. So an emitter may map a value to the item of its canonical form and then
/// treat the set as exact. A front end gives it only where it has shown its comparison is no finer than the fold.
/// </summary>
public sealed record IrCanonicalMatch : IrValueMatch
{
    /// <param name="foldName">The fold's name, its key in the file's <c>folds</c>: <c>Latin1_General_100_CI_AS.codepage</c>.</param>
    /// <param name="fold">The fold that gives a value's canonical form.</param>
    public IrCanonicalMatch(string foldName, IrFold fold)
    {
        FoldName = foldName;
        Fold = fold;
    }

    /// <summary>
    /// The fold's name, its key in the file's <c>folds</c>; null throws. The name is the collation's and the kind of string's, not
    /// the fold's content, so two documents can hold different folds under one name; a document can't (<see cref="IrDocumentFolds"/>).
    /// </summary>
    public string FoldName
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>The fold that gives a value's canonical form; null throws.</summary>
    public IrFold Fold
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }
}
