using System.Globalization;
using System.Text.RegularExpressions;

namespace Haruspex.DifferentialTests.QueryMaker;

internal static partial class DataMaker
{
    [GeneratedRegex(@"^(\w+)(?:\((\w+)(?:,(\d+))?\))?$")]
    private static partial Regex TypeParts();

    private sealed partial class Maker
    {
        /// <summary>Rows for a schema made from a seed, each kept to its table's constraints, which are data there (<see cref="TableRule"/>).</summary>
        private DataSet Made(DatabaseSchema schema)
        {
            var emptied = kind == DataKind.Duplicates ? Pick(schema.Tables) : null;
            foreach (var table in schema.Tables)
            {
                var count = table == emptied ? 0 : kind switch
                {
                    DataKind.Edges => 12,
                    DataKind.Duplicates => 8,
                    _ => Next(13),
                };
                var taken = table.Keys.Select(_ => new HashSet<string>(StringComparer.Ordinal)).ToList();
                for (var i = 0; i < count; i++)
                    Row(table, taken);
            }

            return new DataSet(Name(kind), kind, rows);
        }

        /// <summary>Adds a row that meets the table's constraints, or none after a few tries: a small key's values run out.</summary>
        private void Row(Table table, List<HashSet<string>> taken)
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                var possible = true;
                foreach (var column in table.Columns.Where(c => c.Inserted))
                {
                    if (Value(table, column) is not { } value)
                    {
                        possible = false;
                        break;
                    }

                    values[column.Name] = value;
                }

                if (!possible)
                    return;

                // Two rows a filtered index leaves out may share its key, which is what tells it from a key of every row.
                foreach (var key in table.Keys.Where(k => k.Filter is not null && values.GetValueOrDefault(k.Filter) == "NULL"))
                {
                    var before = rows.Where(r => r.Table == table).ToList();
                    if (before.Count == 0 || !Chance(0.5))
                        continue;
                    var like = Pick(before);
                    foreach (var column in key.Columns.Where(c => c != key.Filter && like[c] != "DEFAULT"))
                        values[column] = like[column];
                }

                if (table.Rules.Any(r => r.Holds is { } holds && !holds(values)))
                    continue;

                // A NULL is a value like any other to a unique key, and a filtered index counts only the rows its filter takes.
                var counted = table.Keys.Select((k, i) => (Seen: taken[i], Key: string.Join('\n', k.Columns.Select(c => Comparable(values[c]))), Counts: k.Filter is null || values[k.Filter] != "NULL"))
                    .Where(k => k.Counts).ToList();
                if (counted.Any(k => k.Seen.Contains(k.Key)))
                    continue;
                foreach (var (seen, key, _) in counted)
                    seen.Add(key);

                // A column no constraint reads may be left to its DEFAULT.
                Add(table, [.. values.Select(v => (v.Key, table[v.Key].HasDefault && !table.Reads(table[v.Key]) && Chance(0.3) ? "DEFAULT" : v.Value))]);
                return;
            }
        }

        // A key's text as the database's collation compares it: without case or trailing spaces, or what has no weight in it.
        private static string Comparable(string literal) =>
            literal.Contains('\'', StringComparison.Ordinal)
                ? string.Concat(literal.TrimStart('N').Trim('\'').TrimEnd(' ').ToUpperInvariant().Where(c => !char.IsSurrogate(c)))
                : literal;

        /// <summary>A literal for the column, or null when no row can have one, as where it must refer to an empty table.</summary>
        private string? Value(Table table, Column column)
        {
            if (table.ForeignKeys.FirstOrDefault(k => k.Column == column.Name) is { } key)
            {
                var parents = rows.Where(r => r.Table.Name == key.Parent).Select(r => r[key.Key]).Where(v => v != "NULL").ToList();
                if (column.Nullable && Chance(0.25))
                    return "NULL";
                if (key.Disabled && Chance(0.4))
                    return Ordinary(column);
                return parents.Count > 0 ? (kind == DataKind.Duplicates ? parents[0] : Pick(parents)) : column.Nullable ? "NULL" : null;
            }

            if (table.Rules.FirstOrDefault(r => r.Values.Count > 0 && r.Columns[0] == column.Name) is { } check)
                return Value(column.Name, column.Nullable && check.TakesNull, () => Pick(check.Values), check.Values, s => s);
            if (table.Keys.Any(k => k.Columns.Contains(column.Name)))
            {
                if (column.Nullable && Chance(0.2))
                    return "NULL";
                return column.Family is Family.Int or Family.String or Family.Date && Chance(0.3) ? Pick(Literals.Sought(column.Family)) : Ordinary(column);
            }

            return Value(column.Name, column.Nullable, () => Ordinary(column), Edges(column), s => s);
        }

        /// <summary>An ordinary value of the column's type; a number is small, so a constant in a query may meet it.</summary>
        private string Ordinary(Column column)
        {
            var (type, first, second) = Parts(column.Type);
            string Number(int least, int beyond) => Next(least, beyond).ToString(CultureInfo.InvariantCulture);
            return column.Family switch
            {
                Family.Json => Text(Json(), unicode: true),
                Family.Int => type == "tinyint" ? Number(0, 12) : Number(-3, 12),
                Family.Bit => Number(0, 2),
                Family.Decimal => first == second ? "0." + Next(10).ToString(CultureInfo.InvariantCulture)
                    : second == 0 ? Number(0, 10) : Number(0, 10) + "." + Next(10).ToString(CultureInfo.InvariantCulture),
                Family.Money => Decimal(4, 4, negative: true),
                Family.Float => Float(),
                Family.String => Text(Letters(Next(1, Math.Min(first < 0 ? 12 : first, 12) + 1)), type[0] == 'n'),
                Family.Date => $"'{Day(1990, 2030)}'",
                Family.DateTime2 => $"'{Day(1990, 2030)}T{Clock(type == "datetime2" ? first : 0)}'",
                Family.DateTimeOffset => $"'{Day(1990, 2030)}T{Clock(first)}{Pick(["+00:00", "+14:00", "-14:00", "+05:30"])}'",
                Family.Time => $"'{Clock(first)}'",
                Family.Guid => $"'{Guid()}'",
                Family.Binary => Bytes(Next(first + 1)),
                _ => throw new InvalidOperationException(column.Type),
            };
        }

        /// <summary>The edges of the column's type, as literals.</summary>
        private static string[] Edges(Column column)
        {
            var (type, first, second) = Parts(column.Type);
            // Without a 0 before the point, which would count as a digit more than 38 (1007).
            string Nines()
            {
                var whole = new string('9', first - second);
                return whole + (second == 0 ? "" : "." + new string('9', second));
            }

            return (column.Family, type) switch
            {
                (Family.Json, "json") => [.. JsonTypeEdges.Select(j => Text(j, unicode: true))],
                (Family.Json, _) => [.. JsonEdges.Select(j => Text(j, unicode: true))],
                (_, "tinyint") => ["0", "255"],
                (_, "smallint") => ["-32768", "32767"],
                (_, "int") => ["-2147483648", "2147483647"],
                (_, "bigint") => ["-9223372036854775808", "9223372036854775807"],
                (_, "bit") => ["0", "1"],
                (_, "decimal" or "numeric") => [Nines(), "-" + Nines(), "0"],
                (_, "money") => ["922337203685477.5807", "-922337203685477.5808"],
                (_, "smallmoney") => ["214748.3647", "-214748.3648"],
                (_, "float") => ["1.79E+308", "-1.79E+308", "2.2250738585072014E-308", "-0e0"],
                (_, "real") => ["3.4E+38", "-3.4E+38", "1.18E-38"],
                (Family.String, _) => StringEdges(type[0] == 'n', first),
                (_, "date") => ["'0001-01-01'", "'9999-12-31'"],
                (_, "datetime") => ["'1753-01-01T00:00:00'", "'9999-12-31T23:59:59.997'"],
                (_, "smalldatetime") => ["'1900-01-01T00:00:00'", "'2079-06-06T23:59:00'"],
                (_, "datetime2") => ["'0001-01-01T00:00:00'", $"'9999-12-31T23:59:59{Fraction(first)}'"],
                (_, "datetimeoffset") => ["'0001-01-01T14:00:00+14:00'", $"'9999-12-31T09:59:59{Fraction(first)}-14:00'"],
                (_, "time") => ["'00:00:00'", $"'23:59:59{Fraction(first)}'"],
                (Family.Guid, _) => ["'00000000-0000-0000-0000-000000000000'", "'FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF'"],
                (Family.Binary, _) => ["0x", "0x00", "0x" + new string('F', 2 * first)],
                _ => throw new InvalidOperationException(column.Type),
            };
        }

        private static string Fraction(int digits) => digits == 0 ? "" : "." + new string('9', digits);

        private static string[] StringEdges(bool unicode, int length)
        {
            var limit = length < 0 ? (unicode ? 5000 : 9000) : length;
            string[] edges = ["", " ", "a ", new('x', limit), unicode ? "\U0001D11E" : "é"];
            return [.. edges.Where(e => e.Length <= limit).Select(e => Text(e, unicode))];
        }

        // A type's name and its numbers: a length, -1 for max, or a precision and a scale.
        private static (string Name, int First, int Second) Parts(string type)
        {
            var parts = TypeParts().Match(type);
            var first = parts.Groups[2].Value;
            return (parts.Groups[1].Value, first == "max" ? -1 : first.Length == 0 ? 0 : int.Parse(first, CultureInfo.InvariantCulture),
                parts.Groups[3].Success ? int.Parse(parts.Groups[3].Value, CultureInfo.InvariantCulture) : 0);
        }
    }
}
