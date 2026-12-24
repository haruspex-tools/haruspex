using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Which columns the IR says may be NULL were ever returned NULL. One that never was is a claim a run can't judge: the reason may
/// be wrong, or no row or argument may have met it.
/// </summary>
internal sealed class NullsSeen
{
    private readonly Dictionary<string, (string Reasons, bool Value, bool Null)> columns = new(StringComparer.Ordinal);

    /// <summary>Notes what one call returned in each column of its result sets.</summary>
    public void Add(string procedure, IrDocument ir, IrObject target, IReadOnlySet<(string Path, Seen Seen)> seen)
    {
        foreach (var (result, i) in (target.Results ?? []).Select((r, i) => (r, i)))
        {
            if (result is not { Encoding: IrEncoding.Rowset, Type: IrArray { Items: IrRef row } } || !ir.Types.TryGetValue(row.Name, out var type))
                continue;
            foreach (var (field, position) in type.Fields.Select((f, p) => (f, p)))
            {
                if (field.NullableBecause.Count == 0 || field.Type is IrUnknownType)
                    continue;
                var path = $"results[{i}][].{IrValidator.KeyOf(field, position)}";
                var (_, value, isNull) = columns.GetValueOrDefault(procedure + " " + path);
                columns[procedure + " " + path] = (string.Join(" + ", field.NullableBecause.Select(r => r.Rule.ToString()).Distinct().Order(StringComparer.Ordinal)),
                    value || seen.Contains((path, Seen.Value)), isNull || seen.Contains((path, Seen.Null)));
            }
        }
    }

    /// <summary>Counts the columns said to be nullable, and by reason those with a value in some row and NULL in none.</summary>
    public void Report(BatchReport report)
    {
        report.Nullable = columns.Count;
        foreach (var (reasons, value, isNull) in columns.Values)
        {
            if (value && !isNull)
                BatchReport.Count(report.NeverNull, reasons);
        }
    }
}
