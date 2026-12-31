using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Makes a small schema from a seed: two to four tables whose keys, foreign keys, CHECKs, DEFAULTs, computed columns and types
/// differ from seed to seed, since a claim that rests on a constraint is only tried by the constraints there are. Each constraint
/// is kept as data too (<see cref="TableRule"/>), so the data maker can put rows on its edges.
/// </summary>
internal static class SchemaMaker
{
    /// <summary>One batch in this many keeps the schema written by hand, the only one procedures write to.</summary>
    public const int WrittenEvery = 4;

    /// <summary>The schema of a batch, with the procedures its own call.</summary>
    public static DatabaseSchema For(int seed) => Generator.WithCallees(seed, seed % WrittenEvery == 0 ? Schema.Whole : Make(seed));

    /// <summary>The schema made from a seed.</summary>
    public static DatabaseSchema Make(int seed) => new Maker(new Random(Generator.Mix(seed, 200_000))).Make();

    private static readonly string[] Names = ["alpha", "beta", "gamma", "delta"];

    private sealed class Maker(Random random)
    {
        private readonly List<Table> tables = [];
        private readonly List<Column> columns = [];
        private readonly List<TableRule> rules = [];
        private readonly List<TableKey> keys = [];
        private readonly List<ForeignKey> foreign = [];
        private string name = "";
        private int constraints;

        public DatabaseSchema Make()
        {
            var count = 2 + Next(3);
            for (var i = 0; i < count; i++)
            {
                name = Names[i];
                columns.Clear();
                rules.Clear();
                keys.Clear();
                foreign.Clear();
                constraints = 0;
                Table();
                tables.Add(new Table("qm." + name, [.. columns], [.. foreign]) { Rules = [.. rules], Keys = [.. keys] });
            }

            return DatabaseSchema.Of([.. tables]);
        }

        private void Table()
        {
            PrimaryKey();
            foreach (var parent in tables.Where(_ => Chance(0.6)).ToList())
                Reference(parent);
            var plain = 3 + Next(4);
            for (var i = 0; i < plain; i++)
                Plain();
            Unique();
            if (Chance(0.4))
                CheckOfTwo();
            var computed = Next(3);
            for (var i = 0; i < computed; i++)
                Computed();
        }

        // ---- keys ---------------------------------------------------------------------------------

        private void PrimaryKey()
        {
            var roll = Roll();
            if (roll < 0.1)
                return;
            var first = Add(Pick(KeyTypes), nullable: false);
            string[] key = [first.Name];
            if (roll < 0.3)
                key = [first.Name, Add(Pick(KeyTypes), nullable: false).Name];
            var rule = Rule("pk", key, $"PRIMARY KEY{Pick(["", " NONCLUSTERED"])} ({string.Join(", ", key)})");
            keys.Add(new TableKey(key, Rule: rule.Name));
        }

        /// <summary>A UNIQUE constraint over columns that may be NULL, or a unique index, whole or filtered.</summary>
        private void Unique()
        {
            var fit = columns.Where(c => !c.Computed && KeyTypes.Any(k => k.Family == c.Family) && !c.Type.Contains("max", StringComparison.Ordinal)
                && !keys.Any(k => k.Columns.Contains(c.Name)) && !rules.Any(r => r.Columns.Contains(c.Name) && r.Values.Count > 0)).ToList();
            if (fit.Count == 0 || Chance(0.2))
                return;
            var key = fit.OrderBy(_ => Next(1000)).Take(1 + Next(2)).Select(c => c.Name).ToArray();
            var list = string.Join(", ", key);
            if (Chance(0.4))
            {
                keys.Add(new TableKey(key, Rule: Rule("uq", key, $"UNIQUE ({list})").Name));
                return;
            }

            var filter = Chance(0.75) ? Pick(columns.Where(c => c.Nullable && !c.Computed && c.Family != Family.Json).DefaultIfEmpty(columns[0]).ToList()) : null;
            var index = $"ix_{name}_{++constraints}";
            rules.Add(new TableRule(index, filter is null ? key : [.. key, filter.Name], "")
            {
                After = $"CREATE UNIQUE INDEX {index} ON qm.{name} ({list}){(filter is null ? "" : $" WHERE {filter.Name} IS NOT NULL")};",
            });
            keys.Add(new TableKey(key, filter?.Name, index));
        }

        private void Reference(Table parent)
        {
            // An index can't be referred to when it is filtered, nor a key of two columns by one.
            var fit = parent.Keys.Where(k => k.Columns.Count == 1 && k.Filter is null).ToList();
            if (fit.Count == 0)
                return;
            var to = parent[Pick(fit).Columns[0]];
            var column = Add((to.Type, to.Family), nullable: Chance(0.5));
            var disabled = Chance(0.12);
            var rule = Rule("fk", [column.Name], $"FOREIGN KEY ({column.Name}) REFERENCES {parent.Name} ({to.Name})", disabled);
            foreign.Add(new ForeignKey(column.Name, parent.Name, to.Name) { Rule = rule.Name, Disabled = disabled });
        }

        // ---- columns ------------------------------------------------------------------------------

        private static readonly (string Type, Family Family)[] KeyTypes =
            [("int", Family.Int), ("int", Family.Int), ("bigint", Family.Int), ("smallint", Family.Int), ("char(4)", Family.String), ("nvarchar(10)", Family.String), ("date", Family.Date)];

        private (string Type, Family Family) AnyType()
        {
            var length = Pick([1, 2, 5, 10, 40]);
            var digits = Next(8);
            var precision = Pick([1, 5, 9, 18, 28, 38]);
            var scale = Pick([0, Math.Min(2, precision), precision / 2, precision]);
            return Next(16) switch
            {
                0 or 1 => (Pick(["tinyint", "smallint", "int", "bigint"]), Family.Int),
                2 => ("bit", Family.Bit),
                3 => ($"{Pick(["decimal", "numeric"])}({precision},{scale})", Family.Decimal),
                4 => (Pick(["float", "real"]), Family.Float),
                5 => (Pick(["money", "smallmoney"]), Family.Money),
                6 or 7 or 8 => ($"{Pick(["char", "nchar", "varchar", "nvarchar"])}({length})", Family.String),
                9 => (Pick(["varchar(max)", "nvarchar(max)"]), Family.String),
                10 => ("date", Family.Date),
                11 => (Pick(["datetime", "smalldatetime", $"datetime2({digits})"]), Family.DateTime2),
                12 => ($"datetimeoffset({digits})", Family.DateTimeOffset),
                13 => ($"time({digits})", Family.Time),
                14 => Pick([("uniqueidentifier", Family.Guid), ($"binary({length})", Family.Binary), ($"varbinary({length})", Family.Binary)]),
                _ => (Pick(["json", "json", "json", "nvarchar(max)"]), Family.Json),
            };
        }

        private void Plain()
        {
            var type = AnyType();
            var given = Chance(0.2) ? Defaults.GetValueOrDefault(type.Family) : null;
            var column = Add(type, nullable: Chance(0.6), given);
            if (type is { Type: "nvarchar(max)", Family: Family.Json } && Chance(0.5))
                Rule("ck", [column.Name], $"CHECK (ISJSON({column.Name}) = 1)");
            else if (Chance(0.45))
                Check(column);
        }

        private static readonly Dictionary<Family, string> Defaults = new()
        {
            [Family.Int] = "7",
            [Family.Decimal] = "0",
            [Family.Float] = "0",
            [Family.Money] = "0",
            [Family.Bit] = "1",
            [Family.String] = "''",
            [Family.Date] = "'2024-02-29'",
            [Family.DateTime2] = "'2024-02-29T12:00:00'",
            [Family.Guid] = "'00000000-0000-0000-0000-000000000000'",
        };

        private void Computed()
        {
            Column? Of(Family family) => columns.Where(c => !c.Computed && c.Family == family) is var fit && fit.Any() ? Pick(fit.ToList()) : null;
            var any = Pick(columns.Where(c => !c.Computed).ToList());
            var (sql, family) = Next(9) switch
            {
                0 when Of(Family.Int) is { } c => ($"CASE WHEN {c.Name} > 0 THEN 'more' WHEN {c.Name} < 0 THEN 'less' END", Family.String),
                1 when Of(Family.Int) is { } c => ($"CAST({c.Name} AS bigint) + 1", Family.Decimal),
                2 when Of(Family.String) is { } c => ($"ISNULL({c.Name}, '')", Family.String),
                3 when Of(Family.String) is { } c => ($"LEN({c.Name})", Family.Int),
                4 when Of(Family.String) is { } c => ($"{c.Name} + N'!'", Family.String),
                5 when Of(Family.DateTime2) is { } c => ($"CAST({c.Name} AS date)", Family.Date),
                6 when Of(Family.Bit) is { } c => ($"IIF({c.Name} = 1, N'yes', N'no')", Family.String),
                7 when Of(Family.Int) is { } c => ($"COALESCE({c.Name}, 0)", Family.Int),
                _ => ($"CASE WHEN {any.Name} IS NULL THEN 0 ELSE 1 END", Family.Int),
            };
            // Most of bigint plus one is a bigint; the largest overflows when it is read, so it is a decimal here and cast to one.
            if (family == Family.Decimal)
                sql = sql.Replace("bigint", "decimal(20, 0)", StringComparison.Ordinal);
            columns.Add(new Column(NextName(), "", family, Nullable: true, Computed: true) { Definition = $"AS ({sql}){Pick(["", "", " PERSISTED", " PERSISTED NOT NULL"])}" });
            // NOT NULL refuses the rows that would make it NULL, so it goes only on one that can't be.
            if (columns[^1].Definition.EndsWith("NOT NULL", StringComparison.Ordinal) && !sql.StartsWith("COALESCE", StringComparison.Ordinal) && !sql.StartsWith("ISNULL", StringComparison.Ordinal) && !sql.StartsWith("IIF", StringComparison.Ordinal) && !sql.EndsWith("ELSE 1 END", StringComparison.Ordinal))
                columns[^1] = columns[^1] with { Definition = columns[^1].Definition[..^" NOT NULL".Length] };
        }

        private Column Add((string Type, Family Family) type, bool nullable, string? given = null)
        {
            var column = new Column(NextName(), type.Type, type.Family, nullable)
            {
                Definition = $"{type.Type}{(nullable ? Pick([" NULL", ""]) : " NOT NULL")}{(given is null ? "" : $" DEFAULT {given}")}",
            };
            columns.Add(column);
            return column;
        }

        // The table's first letters and a number: read in a shrunk case beside the generator's own c1, t1 and @a1.
        private string NextName() => name[..2] + (columns.Count + 1).ToString(CultureInfo.InvariantCulture);

        // ---- checks -------------------------------------------------------------------------------

        private void Check(Column column)
        {
            var c = column.Name;
            var (condition, values, takesNull) = column.Family switch
            {
                Family.Int => Next(9) switch
                {
                    0 => ($"{c} IN (1, 2, 5)", ["1", "2", "5"], true),
                    1 => ($"{c} BETWEEN 0 AND 100", ["0", "100", "42"], true),
                    2 => ($"{c} >= 1 AND {c} < 10", ["1", "9", "4"], true),
                    3 => ($"{c} = 1 OR {c} = 7", ["1", "7"], true),
                    4 => ($"{c} IS NULL OR {c} > 0", ["1", "100"], true),
                    5 => ($"{c} IS NOT NULL AND {c} > 0", ["1", "100"], false),
                    6 => ($"NOT ({c} < 0)", ["0", "100"], true),
                    7 => ($"{c} <> 3", ["2", "4", "0"], true),
                    _ => ($"{c} IN (1, 2, NULL)", ["1", "2", "3", "100"], true), // Never false, so it allows every value.
                },
                Family.String when !column.Type.Contains("(1)", StringComparison.Ordinal) => Next(6) switch
                {
                    0 => ($"{c} IN ('a', 'b', 'x')", ["'a'", "'B'", "'x '", "'x'"], true),
                    1 => ($"{c} = 'a' OR {c} = 'b'", ["'a'", "'A'", "'b '"], true),
                    2 => ($"LEN({c}) > 0", ["'a'", "'zz'"], true),
                    3 => ($"{c} <> ''", ["'a'", "'zz'"], true),
                    4 => ($"{c} IS NOT NULL AND {c} IN ('a', 'b')", ["'a'", "'b'"], false),
                    _ => ($"{c} LIKE 'a%'", ["'a'", "'A'", "'ab'"], true),
                },
                Family.String => ($"{c} IN ('Y', 'N')", ["'Y'", "'n'", "'N'"], true),
                Family.Bit => ($"{c} = 1", ["1"], true),
                Family.Decimal or Family.Money or Family.Float => Pick<(string, string[], bool)>([($"{c} >= 0", ["0"], true), ($"{c} IS NOT NULL", ["0"], false)]),
                Family.Date or Family.DateTime2 => ($"{c} >= '20000101'", ["'20000101'", "'20240229'"], true),
                _ => ("", [], true),
            };
            if (condition.Length == 0)
                return;

            // A disabled CHECK holds for no row, so nothing may be read from it: its rows are given what it refuses too.
            var disabled = Chance(0.12);
            string[] outside = column.Family switch
            {
                Family.Int => ["3", "11", "0"],
                Family.String => ["''", "'z'"],
                Family.Bit => ["0"],
                _ => [],
            };
            var rule = new TableRule($"ck_{name}_{++constraints}", [c], $"CHECK ({condition})") { Values = values, TakesNull = takesNull };
            if (disabled)
                rule = rule with { Values = [.. values, .. outside], TakesNull = true, After = Disable(rule.Name) };
            else if (Chance(0.1))
                rule = rule with { Inside = "", After = $"ALTER TABLE qm.{name} WITH {Pick(["CHECK", "NOCHECK"])} ADD CONSTRAINT {rule.Name} CHECK ({condition});" };
            rules.Add(rule);
        }

        /// <summary>A CHECK of two columns, which says little of either alone.</summary>
        private void CheckOfTwo()
        {
            var fit = columns.Where(c => !c.Computed && c.Family == Family.Int && !foreign.Any(k => k.Column == c.Name) && !rules.Any(r => r.Columns.Contains(c.Name))).Take(2).ToList();
            if (fit.Count < 2)
                return;
            var (a, b) = (fit[0].Name, fit[1].Name);
            static decimal? Of(IReadOnlyDictionary<string, string> row, string c) => row[c] == "NULL" ? null : decimal.Parse(row[c], CultureInfo.InvariantCulture);
            var (condition, holds) = Next(3) switch
            {
                0 => ($"{a} <= {b}", (Func<IReadOnlyDictionary<string, string>, bool>)(r => !(Of(r, a) > Of(r, b)))),
                1 => ($"{a} IS NOT NULL OR {b} IS NOT NULL", r => Of(r, a) is not null || Of(r, b) is not null),
                _ => ($"{a} = 1 OR {b} IS NULL", r => Of(r, a) is null or 1 || Of(r, b) is null),
            };
            rules.Add(new TableRule($"ck_{name}_{++constraints}", [a, b], $"CHECK ({condition})") { Holds = holds });
        }

        private TableRule Rule(string kind, IReadOnlyList<string> of, string inside, bool disabled = false)
        {
            var rule = new TableRule($"{kind}_{name}_{++constraints}", of, inside);
            if (disabled)
                rule = rule with { After = Disable(rule.Name) };
            rules.Add(rule);
            return rule;
        }

        private string Disable(string rule) => $"ALTER TABLE qm.{name} NOCHECK CONSTRAINT {rule};";

        private T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];

        private bool Chance(double share) => Roll() < share;

#pragma warning disable CA5394 // Seeded on purpose, so a batch can be made again from its seed; nothing here is a secret.
        private double Roll() => random.NextDouble();

        private int Next(int count) => random.Next(count);
#pragma warning restore CA5394
    }
}
