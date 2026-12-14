namespace Haruspex.Ir;

/// <summary>
/// Every reason a document gives why something may be null or absent, with its JSON path in the document's file, in the order of
/// the file: results' reasons for being absent and missing, named types' fields', each with its sides', then those nested in arrays,
/// records and tuples. Where the reader finds a reason out of place, such as <see cref="IrNullRule.NullAccepted"/> anywhere but a
/// parameter, and where a document's label is chosen (<see cref="IrDocument.Version"/>).
/// </summary>
internal static class IrDocumentReasons
{
    /// <summary>Each reason of <paramref name="document"/> and its path.</summary>
    public static IEnumerable<(string Path, IrNullReason Reason)> Of(IrDocument document)
    {
        foreach (var (obj, i) in document.Objects.Select((o, i) => (o, i)))
        {
            foreach (var (result, k) in (obj.Results ?? []).Select((r, k) => (r, k)))
            {
                foreach (var found in In(result.AbsentBecause, $"$.objects[{i}].results[{k}].absentBecause"))
                    yield return found;
                foreach (var found in In(result.MissingBecause, $"$.objects[{i}].results[{k}].missingBecause"))
                    yield return found;
            }
        }

        foreach (var (name, type) in document.Types.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            foreach (var (field, i) in type.Fields.Select((f, i) => (f, i)))
            {
                foreach (var found in In(field.NullableBecause, $"$.types{IrPath.Key(name)}.fields[{i}].nullableBecause"))
                    yield return found;

                // A side may have a reason its field hasn't: a key one database leaves out when null, and the other lacks, is
                // optional and never null.
                foreach (var found in InSides(field.Sides, $"$.types{IrPath.Key(name)}.fields[{i}].sides"))
                    yield return found;
            }
        }

        foreach (var (path, node) in IrDocumentScalars.Nodes(document))
        {
            var nested = node switch
            {
                IrArray array => In(array.ItemsNullableBecause ?? [], path + ".itemsNullableBecause"),
                IrRecord record => In(record.ValuesNullableBecause, path + ".valuesNullableBecause"),
                IrTuple tuple => tuple.Items.SelectMany((e, j) => In(e.NullableBecause, $"{path}.items[{j}].nullableBecause")),
                _ => [],
            };
            foreach (var found in nested)
                yield return found;
        }
    }

    private static IEnumerable<(string Path, IrNullReason Reason)> InSides(IrFieldSides? sides, string path) => sides switch
    {
        IrBothSides both => InSide(both.Baseline, path + ".baseline").Concat(InSide(both.Candidate, path + ".candidate")),
        IrBaselineOnly only => InSide(only.Baseline, path + ".baseline"),
        IrCandidateOnly only => InSide(only.Candidate, path + ".candidate"),
        _ => [],
    };

    private static IEnumerable<(string Path, IrNullReason Reason)> InSide(IrFieldSide side, string path) => In(side.NullableBecause, path + ".nullableBecause");

    private static IEnumerable<(string Path, IrNullReason Reason)> In(IEnumerable<IrNullReason> reasons, string path) =>
        reasons.Select((reason, i) => ($"{path}[{i}]", reason));
}
