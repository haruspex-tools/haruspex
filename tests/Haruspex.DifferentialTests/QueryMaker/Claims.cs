using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Counts the claims an object's IR makes, by kind, so a batch can say how many it checked: each counts once for each call whose
/// output the validator read against it.
/// </summary>
internal static class Claims
{
    public static IEnumerable<string> Of(IrDocument document, IrObject target)
    {
        if (target.Results is not { } results)
            yield break;

        yield return "result-set count";
        foreach (var result in results)
        {
            if (result.Cardinality == IrCardinality.One)
                yield return "exactly one row";
            else if (result.Cardinality == IrCardinality.AtMostOne)
                yield return "at most one row";

            if (result.Encoding == IrEncoding.Json)
            {
                // A result set of JSON text: the validator parses it and checks its shape, node by node.
                yield return "json document";
                foreach (var claim in Json(document, result.Type, []))
                    yield return claim;
                continue;
            }

            if (result.Type is not IrArray { Items: IrRef row } || !document.Types.TryGetValue(row.Name, out var type))
                continue;

            foreach (var field in type.Fields)
            {
                if (field.Type is IrUnknownType)
                    continue;

                yield return "type";
                if (field.NullableBecause.Count == 0)
                    yield return "never null";
                if (field.Type is IrJsonText text)
                {
                    yield return "json text";
                    if (text.Content is { } content)
                    {
                        foreach (var claim in Json(document, content, []))
                            yield return claim;
                    }
                }

                if (field.Type is IrScalar { Facets: { } facets })
                {
                    if (facets.Length is not null)
                        yield return "length";
                    if (facets.MinLength is not null)
                        yield return "minimum length";
                    if (facets.Digits is not null)
                        yield return "digits";
                    if (facets.Min is not null || facets.Max is not null)
                        yield return "bounds";
                    if (facets.Values is not null)
                        yield return "value set";
                }
            }
        }
    }

    /// <summary>The claims of JSON content: each key always or never there, each value never null, each nested document.</summary>
    private static IEnumerable<string> Json(IrDocument document, IrType type, HashSet<string> seen)
    {
        switch (type)
        {
            case IrRef reference when seen.Add(reference.Name) && document.Types.TryGetValue(reference.Name, out var named):
                foreach (var field in named.Fields)
                {
                    yield return field.Presence == IrPresence.Always ? "json key always there" : "json key there or not";
                    if (field.NullableBecause.Count == 0)
                        yield return "json value never null";
                    foreach (var claim in Json(document, field.Type, seen))
                        yield return claim;
                }

                seen.Remove(reference.Name);
                break;
            case IrArray array:
                yield return "json array";
                foreach (var claim in Json(document, array.Items, seen))
                    yield return claim;
                break;
            case IrTuple tuple:
                yield return "json tuple";
                foreach (var claim in tuple.Items.SelectMany(i => Json(document, i.Type, seen)))
                    yield return claim;
                break;
            case IrRecord record:
                yield return "json record";
                foreach (var claim in Json(document, record.Values, seen))
                    yield return claim;
                break;
            case IrJsonText { Content: { } content }:
                yield return "json text";
                foreach (var claim in Json(document, content, seen))
                    yield return claim;
                break;
            case IrScalar:
                yield return "json scalar";
                break;
            default:
                break;
        }
    }
}
