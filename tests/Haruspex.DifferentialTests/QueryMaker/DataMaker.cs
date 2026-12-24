using System.Globalization;
using System.Text;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Makes a batch's data sets, seeded, leaning on edge values. Every row is made to meet the schema's
/// constraints (keys unique, foreign keys found, CHECKs met), so the server should refuse none; the batch counts any it does, by
/// table. The same seed gives the same rows, byte for byte.
/// </summary>
internal static partial class DataMaker
{
    /// <summary>The data sets of a batch: one of each kind.</summary>
    public static IReadOnlyList<DataSet> Sets(int seed) => Sets(seed, Schema.Whole);

    /// <summary>The data sets of a batch over <paramref name="schema"/>.</summary>
    public static IReadOnlyList<DataSet> Sets(int seed, DatabaseSchema schema) =>
        [.. Enum.GetValues<DataKind>().Select((kind, i) => new Maker(new Random(Generator.Mix(seed, 100_000 + i)), kind).Make(schema) with { Schema = schema })];

    public static string Name(DataKind kind) => kind switch
    {
        DataKind.Empty => "empty",
        DataKind.Edges => "edges",
        DataKind.Duplicates => "duplicates",
        _ => "random",
    };

    private sealed partial class Maker(Random random, DataKind kind)
    {
        private readonly List<Row> rows = [];

        // For Duplicates: the values each column repeats.
        private readonly Dictionary<string, List<string>> repeated = new(StringComparer.Ordinal);

        public DataSet Make(DatabaseSchema schema)
        {
            if (kind == DataKind.Empty)
                return new DataSet(Name(kind), kind, []);
            if (!schema.Writable)
                return Made(schema);

            // In Duplicates, one table is left empty; when it is a parent, its children's foreign keys are NULL or the children are empty too.
            var emptied = kind == DataKind.Duplicates ? Pick(Schema.Tables).Name : null;
            int Count(string table, int edges, int duplicates) => table == emptied ? 0 : kind switch
            {
                DataKind.Edges => edges,
                DataKind.Duplicates => duplicates,
                _ => Next(13),
            };

            var stations = Stations(Count("qm.station", 8, 3));
            var instruments = Instruments(Count("qm.instrument", 10, 6), stations);
            Readings(Count("qm.reading", 16, 12), instruments);
            Memos(Count("qm.memo", 8, 6));
            return new DataSet(Name(kind), kind, rows);
        }

        private List<string> Stations(int count)
        {
            var ids = new List<string>();
            var codes = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < count; i++)
            {
                var id = Unique(ids, () => Edge(0.5) ? Pick(["-2147483648", "2147483647", "0", "-1"]) : Next(1, 1000).ToString(CultureInfo.InvariantCulture));
                if (id is null)
                    continue;

                // code is unique under the database's collation, which ignores case and trailing spaces.
                string? code = null;
                for (var attempt = 0; attempt < 20 && code is null; attempt++)
                {
                    var candidate = Edge(0.4) ? Pick(["", "ZZZZ", " A", "a", "a1  "]) : Letters(4);
                    if (codes.Add(candidate.TrimEnd(' ').ToUpperInvariant()))
                        code = candidate;
                }

                if (code is null)
                    continue;

                ids.Add(id);
                Add(Schema.Station,
                    ("station_id", id),
                    ("code", Text(code, unicode: false)),
                    ("name", String("nvarchar", 40, nullable: false)),
                    ("region", Value("region", true, () => Pick(["north", "south", "east", "west"]), ["NORTH", "south ", "East", "west"], s => Text(s, false))),
                    ("elevation_m", Value("elevation_m", true, () => Next(-400, 8801).ToString(CultureInfo.InvariantCulture), ["-400", "8800", "0"], s => s)),
                    ("opened", Value("opened", false, () => Day(1900, 2100), ["0001-01-01", "9999-12-31", "2024-02-29"], s => $"'{s}'")),
                    ("active", Value("active", false, () => Next(2).ToString(CultureInfo.InvariantCulture), ["0", "1"], s => s)));
            }

            return ids;
        }

        private List<string> Instruments(int count, List<string> stations)
        {
            var ids = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var id = Unique(ids, () => Edge(0.4) ? Pick(["-9223372036854775808", "9223372036854775807", "0"]) : Next(1, 100_000).ToString(CultureInfo.InvariantCulture));
                if (id is null)
                    continue;

                ids.Add(id);
                var station = stations.Count == 0 || Chance(kind == DataKind.Edges ? 0.3 : 0.1) ? "NULL"
                    : kind == DataKind.Duplicates ? stations[0] : Pick(stations);
                Add(Schema.Instrument,
                    ("instrument_id", id),
                    ("station_id", station),
                    ("kind", Value("kind", false, () => Next(1, 6).ToString(CultureInfo.InvariantCulture), ["1", "5"], s => s)),
                    ("serial", String("varchar", 20, nullable: true)),
                    ("calibrated_at", Value("calibrated_at", true, () => Day(1900, 2100) + "T" + Clock(3), ["0001-01-01T00:00:00.000", "9999-12-31T23:59:59.999"], s => $"'{s}'")),
                    ("tolerance", Value("tolerance", true, () => Decimal(5, 4, negative: false), ["0", "99999.9999", "0.0001"], s => s)),
                    ("tag", Value("tag", false, Guid, ["00000000-0000-0000-0000-000000000000", "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"], s => $"'{s}'")),
                    ("fingerprint", Value("fingerprint", true, () => Bytes(Next(17)), ["0x", "0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", "0x00"], s => s)));
            }

            return ids;
        }

        private void Readings(int count, List<string> instruments)
        {
            if (instruments.Count == 0)
                return;

            // (instrument_id, taken_at) is unique, and datetimeoffset values compare by their instant in UTC.
            var taken = new HashSet<(string, DateTime)>();
            for (var i = 0; i < count; i++)
            {
                var instrument = kind == DataKind.Duplicates ? instruments[Next(Math.Min(2, instruments.Count))] : Pick(instruments);
                (string Text, DateTime Utc)? at = null;
                for (var attempt = 0; attempt < 20 && at is null; attempt++)
                {
                    var candidate = Edge(0.3)
                        ? Pick([("0001-01-01T14:00:00.00+14:00", new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                            ("9999-12-31T09:59:59.99-14:00", new DateTime(9999, 12, 31, 23, 59, 59, 990, DateTimeKind.Utc)),
                            ("2024-06-01T00:00:00.00+00:00", new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc)),
                            ("2024-06-01T05:30:00.00+05:30", new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc))])
                        : Offset();
                    if (taken.Add((instrument, candidate.Item2)))
                        at = candidate;
                }

                if (at is not { } when)
                    continue;

                Add(Schema.Reading,
                    ("instrument_id", instrument),
                    ("taken_at", $"'{when.Text}'"),
                    ("value", Value("value", true, Float, ["1.79E+308", "-1.79E+308", "2.2250738585072014E-308", "-0e0", "0e0"], s => s)),
                    ("quality", Value("quality", true, Float, ["3.4E+38", "-3.4E+38", "1.18E-38"], s => s)),
                    ("cost", Value("cost", true, () => Decimal(6, 4, negative: true), ["922337203685477.5807", "-922337203685477.5808", "0"], s => s)),
                    ("flag", Value("flag", false, () => Pick(["A", "B", "X"]), ["a", "b", "x"], s => Text(s, false))),
                    ("batch", Value("batch", true, () => Next(0, 100).ToString(CultureInfo.InvariantCulture), ["-32768", "32767"], s => s)),
                    ("note", String("nvarchar", -1, nullable: true)));
            }
        }

        private void Memos(int count)
        {
            for (var i = 0; i < count; i++)
            {
                // A heap: in Duplicates, a row may repeat the one before it entirely.
                if (kind == DataKind.Duplicates && rows.Count > 0 && rows[^1].Table == Schema.Memo && Chance(0.5))
                {
                    rows.Add(rows[^1] with { });
                    continue;
                }

                Add(Schema.Memo,
                    ("memo_id", Value("memo_id", false, () => Next(1, 5).ToString(CultureInfo.InvariantCulture), ["-2147483648", "2147483647"], s => s)),
                    ("body", String("varchar", -1, nullable: true)),
                    ("at", Value("at", true, () => Clock(0), ["00:00:00", "23:59:59"], s => $"'{s}'")),
                    ("weight", Value("weight", true, () => Decimal(10, 10, negative: true),
                        ["9999999999999999999999999999.9999999999", "-9999999999999999999999999999.9999999999", "0.0000000001"], s => s)),
                    ("ord", Value("ord", true, () => Next(0, 1000).ToString(CultureInfo.InvariantCulture), ["-9223372036854775808", "9223372036854775807"], s => s)),
                    ("doc", Value("doc", true, Json, JsonEdges, s => Text(s, unicode: true))),
                    ("spec", Value("spec", true, Json, JsonTypeEdges, s => Text(s, unicode: true))));
            }
        }

        // JSON a column may hold: objects and arrays only, which is all the json type takes; the keys the generator's paths read
        // (a, s, n, o, o.b, arr), a key twice, JSON null against SQL NULL, nesting, the largest double and a long string.
        private static readonly string[] JsonEdges =
        [
            "{}", "[]", "{\"a\":null}", "[{\"a\":1},{\"a\":2,\"s\":\"x\"}]", "{\"a\":1,\"a\":2}",
            "{\"o\":{\"b\":true,\"o\":{\"b\":false}},\"arr\":[1,\"two\",null,1.5e300]}",
            "{\"s\":\"crème café\",\"n\":-1.7976931348623157e308}", "[[[[[]]]]]", "{\"s\":\"" + new string('x', 5000) + "\"}",
        ];

        // The json type keeps a float as a decimal of ten places, and refuses one of 1e38 or more (1007).
        private static readonly string[] JsonTypeEdges = [.. JsonEdges.Where(j => !j.Contains("e30", StringComparison.Ordinal)), "{\"n\":1.5e20,\"arr\":[1,\"two\",null,-1.5e-11]}"];

        private string Json() => Next(3) switch
        {
            0 => $"{{\"a\":{Next(100).ToString(CultureInfo.InvariantCulture)},\"s\":\"{Letters(3)}\"}}",
            1 => $"[{Next(10).ToString(CultureInfo.InvariantCulture)},\"{Letters(2)}\",null]",
            _ => $"{{\"o\":{{\"b\":{(Next(2) == 0 ? "true" : "false")}}},\"arr\":[{Next(10).ToString(CultureInfo.InvariantCulture)}]}}",
        };

        private void Add(Table table, params (string Column, string Value)[] values) => rows.Add(new Row(table, values));

        // ---- values -------------------------------------------------------------------------------

        /// <summary>
        /// A column's value as a literal: NULL where allowed, an edge, or an ordinary value, as the kind weighs them; in Duplicates,
        /// one of the first two values the column took.
        /// </summary>
        private string Value(string column, bool nullable, Func<string> ordinary, IReadOnlyList<string> edges, Func<string, string> literal)
        {
            var (nulls, edgeShare) = kind == DataKind.Edges ? (0.3, 0.55) : (0.1, 0.15);
            if (kind == DataKind.Duplicates && repeated.TryGetValue(column, out var seen) && seen.Count >= 2)
                return Pick(seen);

            var value = nullable && Chance(nulls) ? "NULL" : literal(Chance(edgeShare) ? Pick(edges) : ordinary());
            if (kind == DataKind.Duplicates)
            {
                if (!repeated.TryGetValue(column, out var list))
                    repeated[column] = list = [];
                list.Add(value);
            }

            return value;
        }

        /// <summary>A string for a column of <paramref name="type"/> and <paramref name="length"/> (-1 for max).</summary>
        private string String(string type, int length, bool nullable)
        {
            var unicode = type[0] == 'n';
            var limit = length < 0 ? (unicode ? 5000 : 9000) : length;
            List<string> edges = ["", " ", "a ", new('x', limit)];
            if (unicode)
            {
                // A supplementary character takes two UTF-16 code units: half as many fill the column.
                edges.Add(string.Concat(Enumerable.Repeat("\U0001D11E", Math.Min(limit, 8000) / 2)));
                edges.Add("crème café");
            }
            else
            {
                edges.Add("café");
            }

            // A short column takes only the edges that fit it.
            edges.RemoveAll(e => e.Length > limit);

            return Value($"{type}({length})", nullable, () => Letters(Next(1, Math.Min(limit, 12) + 1)), edges, s => Text(s, unicode));
        }

        // Letters and digits, upper case and lower, which a case-insensitive collation compares alike.
        private static readonly string Alphabet = string.Concat(
            Enumerable.Range('A', 26).Concat(Enumerable.Range('a', 26)).Concat(Enumerable.Range('0', 10)).Select(c => (char)c));

        private static string Text(string s, bool unicode) => (unicode ? "N'" : "'") + s.Replace("'", "''", StringComparison.Ordinal) + "'";

        private string Letters(int count)
        {
            var text = new StringBuilder(count);
            for (var i = 0; i < count; i++)
                text.Append(Alphabet[Next(Alphabet.Length)]);
            return text.ToString();
        }

        private string Day(int from, int to) =>
            new DateOnly(Next(from, to), Next(1, 13), Next(1, 29)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private string Clock(int digits)
        {
            var time = $"{Next(24):D2}:{Next(60):D2}:{Next(60):D2}";
            return digits == 0 ? time : time + "." + Next((int)Math.Pow(10, digits)).ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        private (string, DateTime) Offset()
        {
            var utc = new DateTime(Next(1900, 2100), Next(1, 13), Next(1, 29), Next(24), Next(60), Next(60), Next(100) * 10, DateTimeKind.Utc);
            var minutes = Next(-56, 57) * 15;
            var local = utc.AddMinutes(minutes);
            var sign = minutes < 0 ? "-" : "+";
            var text = local.ToString("yyyy-MM-ddTHH:mm:ss.ff", CultureInfo.InvariantCulture) + sign
                + (Math.Abs(minutes) / 60).ToString("D2", CultureInfo.InvariantCulture) + ":" + (Math.Abs(minutes) % 60).ToString("D2", CultureInfo.InvariantCulture);
            return (text, utc);
        }

        private string Decimal(int whole, int fraction, bool negative)
        {
            var integer = Next((int)Math.Pow(10, Math.Min(whole, 9)));
            var part = Next((int)Math.Pow(10, Math.Min(fraction, 9)));
            var sign = negative && Chance(0.3) ? "-" : "";
            return $"{sign}{integer.ToString(CultureInfo.InvariantCulture)}.{part.ToString("D" + Math.Min(fraction, 9).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}";
        }

        private string Float() => ((Next(2_000_001) - 1_000_000) / 1000.0).ToString("R", CultureInfo.InvariantCulture) + "e0";

        private string Guid()
        {
            var bytes = new byte[16];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)Next(256);
            return new Guid(bytes).ToString("D", CultureInfo.InvariantCulture).ToUpperInvariant();
        }

        private string Bytes(int count)
        {
            var text = new StringBuilder("0x", 2 + (2 * count));
            for (var i = 0; i < count; i++)
                text.Append(Next(256).ToString("X2", CultureInfo.InvariantCulture));
            return text.ToString();
        }

        /// <summary>A value not yet in <paramref name="taken"/>, or null after a few tries.</summary>
        private static string? Unique(List<string> taken, Func<string> next)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var value = next();
                if (!taken.Contains(value))
                    return value;
            }

            return null;
        }

        private bool Edge(double share) => Chance(kind == DataKind.Edges ? share : share / 3);

        private T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];

#pragma warning disable CA5394 // Seeded on purpose, so a batch can be made again from its seed; nothing here is a secret.
        private bool Chance(double share) => random.NextDouble() < share;

        private int Next(int count) => random.Next(count);

        private int Next(int least, int beyond) => random.Next(least, beyond);
#pragma warning restore CA5394
    }
}
