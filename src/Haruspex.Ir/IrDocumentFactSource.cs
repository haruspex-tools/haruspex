namespace Haruspex.Ir;

/// <summary>
/// Where a document first holds a fact from a kind of source that a version added: an XML schema collection's (0.35,
/// <see cref="IrFactSourceKind.XmlSchema"/>) or a filter's (0.41, <see cref="IrFactSourceKind.Filter"/>). What
/// <see cref="IrDocument.HoldsSchemaFacts"/> and <see cref="IrDocument.HoldsFilterFacts"/> ask, and where the reader says one is out
/// of place in an older document.
/// </summary>
internal static class IrDocumentFactSource
{
    /// <summary>The path of the first facet from <paramref name="kind"/>, in the order of the file; null when there is none.</summary>
    public static string? First(IrDocument document, IrFactSourceKind kind)
    {
        foreach (var (path, node) in IrDocumentScalars.Nodes(document))
        {
            if (node is IrScalar { Facets: { } facets } && Facet(facets, kind) is { } name)
                return path + ".facets." + name;
        }

        return null;
    }

    /// <summary>The name of the first facet from <paramref name="kind"/>, as the file writes it, or null.</summary>
    private static string? Facet(IrFacets facets, IrFactSourceKind kind) =>
        facets.Length is { } length && length.From.Kind == kind ? (length.IsFixed ? "length" : "maxLength")
        : facets.MinLength is { } minLength && minLength.From.Kind == kind ? "minLength"
        : facets.Digits is { } digits && digits.From.Kind == kind ? "digits"
        : facets.Min is { } min && min.From.Kind == kind ? "min"
        : facets.Max is { } max && max.From.Kind == kind ? "max"
        : facets.Values?.From.Any(f => f.Kind == kind) == true ? "values"
        : null;
}
