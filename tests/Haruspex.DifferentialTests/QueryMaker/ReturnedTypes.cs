using System.Globalization;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Holds the SQL type the IR gives each column to the one the driver reports with the rows, in every result set a call returned.
/// The server's own description (<see cref="Batch.DescribeAsync"/>) covers only the first.
/// </summary>
internal static class ReturnedTypes
{
    /// <summary>Each column whose two types differ.</summary>
    /// <param name="ir">The document.</param>
    /// <param name="target">The procedure's object in it.</param>
    /// <param name="results">What the call returned.</param>
    /// <param name="declared">Whether haruspex was told of the database's collation
    /// (<see cref="Inference.Collation"/>).</param>
    /// <param name="schema">The script of the schema.</param>
    /// <param name="procedure">The procedure's <c>CREATE PROCEDURE</c>.</param>
    public static IEnumerable<(string Signature, string Message)> Differences(IrDocument ir, IrObject target, IReadOnlyList<ObservedResultSet> results, bool declared, string schema, string procedure)
    {
        foreach (var (path, sql, observed) in Columns(ir, target, results))
        {
            var (ours, theirs) = (Plain(sql), Plain(observed));
            if (ours == theirs || MayBeLonger(path[(path.LastIndexOf('.') + 1)..], ours, theirs, declared, schema, procedure))
                continue;
            var (ourName, theirName) = (ours.Split('(')[0], theirs.Split('(')[0]);
            yield return (
                ourName == theirName ? $"returned type {ourName}: the IR's length or digits differ" : $"returned type: the IR says {ourName}, the driver {theirName}",
                $"{path}: the IR says {sql}, the driver reports {observed}");
        }
    }

    /// <summary>Each column whose two types are compared: its path, the IR's type and the driver's.</summary>
    public static IEnumerable<(string Path, string Sql, string Observed)> Columns(IrDocument ir, IrObject target, IReadOnlyList<ObservedResultSet> results)
    {
        if (target.Results is not { } claimed)
            yield break;

        // Result sets are positional: only trailing ones may be missing. A union of rows, one for each statement that may
        // return the set, names no one type for a column, and the validator holds the values to it.
        foreach (var ((result, observed), i) in claimed.Zip(results).Select((pair, i) => (pair, i)))
        {
            if (result is not { Encoding: IrEncoding.Rowset, Type: IrArray { Items: IrRef row } } || !ir.Types.TryGetValue(row.Name, out var type))
                continue;
            foreach (var (field, position) in type.Fields.Select((f, p) => (f, p)))
            {
                if (field.Type is IrScalar { Sql: { } sql } && position < observed.ColumnTypes.Count)
                    yield return ($"results[{i}][].{IrValidator.KeyOf(field, position)}", sql, observed.ColumnTypes[position]);
            }
        }
    }

    /// <summary>
    /// Whether haruspex claims a string longer than SQL Server makes it, as it does for one cut by characters whose collation
    /// it doesn't know (decision 0243).
    /// </summary>
    /// <param name="ours">The IR's type.</param>
    /// <param name="theirs">The server's.</param>
    public static bool IsWidest(string ours, string theirs) =>
        ours.Split('(', ')') is ["varchar" or "nvarchar", var claimed, _] && theirs.Split('(', ')') is [var name, var made, _] && ours.StartsWith(name + "(", StringComparison.Ordinal)
        && int.TryParse(claimed, CultureInfo.InvariantCulture, out var longest) && int.TryParse(made, CultureInfo.InvariantCulture, out var length) && longest > length;

    /// <summary>
    /// Whether a column's type may be longer than SQL Server's: any string's where the collation isn't declared. Told of it,
    /// haruspex claims the length exactly but for a string cut out of a computed column or of the names <c>UNPIVOT</c> gives (<see cref="ComputedCuts"/>), so any
    /// other that is longer is a finding.
    /// </summary>
    public static bool MayBeLonger(string column, string ours, string theirs, bool declared, string schema, string procedure) =>
        IsWidest(ours, theirs) && (!declared || ComputedCuts.Of(schema, procedure).Contains(column));

    // The driver reports numeric as decimal, which are one type under two names.
    private static string Plain(string type)
    {
        type = type.Replace(" ", "", StringComparison.Ordinal);
        return type.StartsWith("numeric", StringComparison.OrdinalIgnoreCase) ? "decimal" + type["numeric".Length..] : type;
    }
}
