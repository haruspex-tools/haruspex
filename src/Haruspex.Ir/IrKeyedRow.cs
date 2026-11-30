using System.Globalization;
using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// A row type as a reader that keys a row by column name receives it, as the mssql driver does: a reader convention, beside the
/// others the README states under "Results", and nothing the document holds. The document records each column without a name in
/// its place (<see cref="IrField.Unnamed"/>), as SQL Server sends it; this says what such a reader makes of them.
/// </summary>
/// <remarks>
/// <para>
/// SQL Server sends a column without a name under the name <c>""</c>, so such a reader puts every one under the key <c>""</c>.
/// The mssql driver (12.7.14, <c>lib/tedious/request.js</c>, and its other back end alike) does so by one rule
/// for every column: a value whose key already holds one that is neither null nor undefined joins it in an array, and otherwise
/// takes the key, overwriting a null. So, observed in <c>MssqlDriverObservationTests.UnnamedColumns.cs</c>:
/// </para>
/// <list type="bullet">
/// <item>one column without a name is the value of <c>""</c>, null included (<see cref="IrKeyedFold.One"/>);</item>
/// <item>several are an array of every one, in order, nulls kept, once the first has a value; so when the first is proved never
/// null, <c>""</c> is a tuple of all of them (<see cref="IrKeyedFold.InOrder"/>);</item>
/// <item>when the first may be null, a NULL before the first value is lost: <c>""</c> is a value, an array of fewer, or null,
/// row by row, and which column a value came from can't be told. It is unknown (<see cref="IrKeyedFold.Varies"/>).</item>
/// </list>
/// <para>
/// No column with a name is ever named <c>""</c>, which SQL Server refuses (1038), so the key never collides with one. Why:
/// docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
/// </para>
/// </remarks>
public static class IrKeyedRow
{
    /// <summary>The key a reader by name finds every column without a name under.</summary>
    public const string Key = "";

    /// <summary>
    /// How the columns without a name of <paramref name="row"/> arrive under <see cref="Key"/>, or null when it has none.
    /// </summary>
    public static IrKeyedColumns? Unnamed(IrObjectType row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var columns = row.Fields.Select((f, i) => (Field: f, Position: i + 1)).Where(c => c.Field.Unnamed).ToList();
        if (columns.Count == 0)
            return null;
        var fold = columns.Count == 1 ? IrKeyedFold.One : columns[0].Field.Nullable ? IrKeyedFold.Varies : IrKeyedFold.InOrder;
        return new IrKeyedColumns([.. columns.Select(c => c.Position)], [.. columns.Select(c => c.Field)], fold);
    }

    /// <summary>
    /// The fields of <paramref name="row"/> as such a reader receives them: each field with a name as it is, and, in the place of
    /// the first column without a name, one field keyed <see cref="Key"/> (<see cref="Field"/>). The row's own fields when it has no
    /// column without a name.
    /// </summary>
    public static EquatableArray<IrField> Fields(IrObjectType row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Unnamed(row) is not { } unnamed)
            return row.Fields;
        var first = unnamed.Positions[0] - 1;
        return [.. row.Fields.Select((f, i) => i == first ? Field(unnamed) : f).Where((f, i) => !row.Fields[i].Unnamed || i == first)];
    }

    /// <summary>
    /// The one field keyed <see cref="Key"/> that <paramref name="columns"/> arrive as: one column's own type and nulls; a tuple of
    /// every one, never null itself, when the first is never null; and unknown when the first may be null. Its presence is theirs:
    /// in a combined document, the columns only one database has may all be absent (the combination refuses any other mix).
    /// </summary>
    public static IrField Field(IrKeyedColumns columns)
    {
        var first = columns.Fields[0];
        return columns.Fold switch
        {
            IrKeyedFold.One => first with { Name = Key },
            IrKeyedFold.InOrder => new IrField(Key, new IrTuple([.. columns.Fields.Select(f => new IrElement(f.Type, f.NullableBecause))]), first.Presence, []),
            _ => new IrField(Key, new IrUnknownType(IrUnknownReason.UnnamedColumn), first.Presence, []),
        };
    }

    /// <summary>
    /// Why the key <see cref="Key"/> is what it is, in one sentence for a comment above it: which columns it holds, and what to do
    /// to have each under a name of its own.
    /// </summary>
    public static string Explanation(IrKeyedColumns columns)
    {
        var places = Places(columns.Positions);
        return columns.Fold switch
        {
            IrKeyedFold.One => $"{places} has no name, so the mssql driver keys it \"\"; give it an alias to name it.",
            IrKeyedFold.InOrder => $"{places} have no name, so the mssql driver puts them under \"\" in an array, in order; give each an alias to name it.",
            _ => $"{places} have no name, and the mssql driver puts them under \"\" dropping each NULL before the first value, so what arrives changes row by row; give each an alias to name it.",
        };
    }

    /// <summary>The fields of <paramref name="fields"/> that have a name, with it: every one but a column without a name.</summary>
    public static IEnumerable<(string Name, IrField Field)> Named(IEnumerable<IrField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var field in fields)
        {
            if (field.Name is { } name)
                yield return (name, field);
        }
    }

    /// <summary>The columns at <paramref name="positions"/> in words: <c>Column 2</c>, <c>Columns 2 and 4</c>.</summary>
    public static string Places(IReadOnlyList<int> positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        var numbers = positions.Select(p => p.ToString(CultureInfo.InvariantCulture)).ToList();
        return numbers.Count == 1 ? $"Column {numbers[0]}" : $"Columns {string.Join(", ", numbers.SkipLast(1))} and {numbers[^1]}";
    }
}
