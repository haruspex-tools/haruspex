using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>The folds a document's canonical value sets carry, gathered by name: what the file's <c>folds</c> holds.</summary>
public static class IrDocumentFolds
{
    /// <summary>
    /// The folds the document's canonical matches carry, by name, wherever a type stands: the parameters, the results, the type
    /// table and the table types' columns. A table type with an identity, computed or rowversion column has no row type, so its
    /// column is the only place its set stands. The writer writes exactly these as <c>folds</c>, and the reader refuses a file whose
    /// table holds any other.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Two sets carry different folds under one name. A fold's name is its collation's and its kind of string's, not its content, so
    /// a step that brings sets together from two documents (combining two databases) can make one; that step's rule is to keep
    /// only one, and this is its fault.
    /// </exception>
    public static EquatableMap<string, IrFold> Of(IrDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var folds = new Dictionary<string, IrFold>(StringComparer.Ordinal);
        foreach (var (path, scalar) in IrDocumentScalars.Of(document))
        {
            if (scalar.Facets?.Values?.Match is not IrCanonicalMatch canonical)
                continue;
            if (!folds.TryAdd(canonical.FoldName, canonical.Fold) && folds[canonical.FoldName] != canonical.Fold)
                throw new InvalidOperationException($"Two value sets carry different folds named {canonical.FoldName}, the second at {path}: a fold's name says one fold.");
        }

        return folds.ToEquatableMap(f => f.Key, f => f.Value);
    }
}
