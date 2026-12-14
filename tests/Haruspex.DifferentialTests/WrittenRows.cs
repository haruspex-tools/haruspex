using System.Data;
using System.Data.SqlTypes;
using System.Globalization;
using System.Text;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A rowset's rows as SQL Server itself writes them in JSON, from the values the driver read: a form that belongs to no driver.
/// <see cref="JsonSchemaAcceptanceTests"/> validates them, and <see cref="RecordedRowsTests"/> keeps them for backends that aren't
/// haruspex's own.
/// </summary>
internal static class WrittenRows
{
    /// <summary>
    /// Each row of a rowset as SQL Server writes it with <c>FOR JSON PATH, INCLUDE_NULL_VALUES</c>: the row's values sent back as
    /// parameters, each cast to its column's type, so the server writes each in its own form (a <c>time(7)</c>'s seven digits, a
    /// <c>float</c>'s exponent form). Text and binary go back as they are, which writes the same string, so a value is never
    /// converted through a collation's code page; so does a column of the <c>json</c> type, which is text in a rowset. An empty list for a JSON result, which the server wrote already.
    /// </summary>
    /// <param name="session">The session the server writes them in: one for many rowsets, since opening one takes longer than a rowset does.</param>
    /// <param name="set">The rowset.</param>
    /// <param name="token">Cancels the wait for the server.</param>
    /// <param name="lossless">
    /// Whether a <c>float</c> or <c>real</c> comes as a string of the 17 digits that hold any of them (<c>CONVERT</c>'s style 3).
    /// <c>FOR JSON</c> writes 16 of a <c>float</c> and 8 of a <c>real</c>, so some values come back from it as another.
    /// </param>
    public static async Task<IReadOnlyList<string>> OfAsync(ReadSession session, ObservedResultSet set, CancellationToken token, bool lossless = false)
    {
        if (set.Rows.Count == 0 || set.ColumnTypes.Count == 0)
            return [];
        var select = string.Join(", ", set.ColumnTypes.Select((type, c) => $"{(lossless && IsFloat(type) ? $"CONVERT(varchar(30), {Value(c, type)}, 3)" : Value(c, type))} AS [{Position(c)}]"));
        var rows = new List<string>();
        foreach (var row in set.Rows)
        {
            await using var command = session.Command($"SELECT {select} FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER;");
            for (var c = 0; c < row.Count; c++)
                command.Parameters.Add(Parameter($"@p{c.ToString(CultureInfo.InvariantCulture)}", row[c]));
            var text = new StringBuilder();
            await using (var reader = await command.ExecuteReaderAsync(token))
            {
                while (await reader.ReadAsync(token))
                    text.Append(reader.GetString(0));
            }

            rows.Add(text.ToString());
        }

        return rows;
    }

    /// <summary>Whether a column's type is <c>float</c> or <c>real</c>, whose values <c>FOR JSON</c> writes with fewer digits than some need.</summary>
    public static bool IsFloat(string type) => type is "float" or "real";

    /// <summary>The key a column's value is written under: its position, since a rowset's names may repeat or be empty, which FOR JSON refuses.</summary>
    public static string Position(int column) => "c" + column.ToString(CultureInfo.InvariantCulture);

    /// <summary>The parameter for column <paramref name="column"/>, cast to its type unless it is text or binary.</summary>
    private static string Value(int column, string sqlType)
    {
        var parameter = "@p" + column.ToString(CultureInfo.InvariantCulture);
        var name = sqlType.Split('(')[0];

        // A column of the json type too: FOR JSON would embed it, but in a rowset it is JSON text, a string to parse, which is what
        // every driver hands over and what the IR claims (decision 0051).
        // SqlClient rewrites XML as it reads it (<a/> as <a />), so it is given back to the server to write: as xml, with every space
        // kept (CONVERT's style 1), and as text again, which is what it sends a driver that takes XML as text.
        if (name == "xml")
            return $"CONVERT(nvarchar(max), CONVERT(xml, {parameter}, 1))";
        return name is "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "sysname" or "binary" or "varbinary" or "image" or "json"
            ? parameter
            : $"CAST({parameter} AS {sqlType})";
    }

    /// <summary>
    /// A value read by SqlClient as a parameter that holds it exactly: dates and times at the most precise scale, decimals at their
    /// own precision and scale, floats as doubles, text as <c>nvarchar(max)</c>.
    /// </summary>
    private static SqlParameter Parameter(string name, object? value) => value switch
    {
        null => new SqlParameter(name, SqlDbType.NVarChar, -1) { Value = DBNull.Value },
        string s => new SqlParameter(name, SqlDbType.NVarChar, -1) { Value = s },
        byte[] b => new SqlParameter(name, SqlDbType.VarBinary, -1) { Value = b },
        DateTime d => new SqlParameter(name, SqlDbType.DateTime2) { Scale = 7, Value = d },
        DateTimeOffset d => new SqlParameter(name, SqlDbType.DateTimeOffset) { Scale = 7, Value = d },
        TimeSpan t => new SqlParameter(name, SqlDbType.Time) { Scale = 7, Value = t },
        decimal d => Exact(name, new SqlDecimal(d)),
        SqlDecimal d => Exact(name, d),
        double d => new SqlParameter(name, SqlDbType.Float) { Value = d },
        float f => new SqlParameter(name, SqlDbType.Real) { Value = f },
        _ => new SqlParameter(name, value),
    };

    private static SqlParameter Exact(string name, SqlDecimal value) =>
        new(name, SqlDbType.Decimal) { Precision = value.Precision, Scale = value.Scale, SqlValue = value };
}
