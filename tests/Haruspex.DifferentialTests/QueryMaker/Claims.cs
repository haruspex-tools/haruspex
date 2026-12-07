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

            if (result.Type is not IrArray { Items: IrRef row } || !document.Types.TryGetValue(row.Name, out var type))
                continue;

            foreach (var field in type.Fields)
            {
                if (field.Type is IrUnknownType)
                    continue;

                yield return "type";
                if (field.NullableBecause.Count == 0)
                    yield return "never null";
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
}
