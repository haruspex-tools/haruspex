using System.Globalization;

namespace Haruspex.DifferentialTests;

#pragma warning disable CA5394 // The same seed gives the same tables, which is the point; nothing here is secret.

/// <summary>
/// Tables made at random of the forms a <c>CREATE TABLE</c> takes, near the edges of what SQL Server accepts: some it refuses, and most
/// it creates. Each is named after its place, and references only tables before it.
/// </summary>
/// <param name="random">Where the choices come from.</param>
internal sealed class RandomTables(Random random)
{
    private static readonly string[] Types =
    [
        "int", "int", "int", "bigint", "smallint", "tinyint", "bit", "decimal(9,2)", "decimal(18,0)", "numeric(38,38)", "decimal", "money", "smallmoney", "float", "real", "float(24)",
        "char(10)", "char(900)", "char(901)", "varchar(20)", "varchar(8000)", "varchar(max)", "nchar(10)", "nchar(850)", "nvarchar(20)", "nvarchar(4000)", "nvarchar(max)", "sysname",
        "binary(8)", "binary(1700)", "varbinary(20)", "varbinary(max)", "date", "time", "time(3)", "datetime", "smalldatetime", "datetime2", "datetime2(3)", "datetimeoffset(2)",
        "uniqueidentifier", "rowversion", "text", "ntext", "image", "xml", "json", "sql_variant", "vector(3)", "geography", "geometry", "hierarchyid", "dbo.code", "dbo.amount", "char(3000)", "nchar(1500)",
    ];

    /// <summary>Types no key can be over, or no index.</summary>
    private static readonly string[] Unkeyed = ["varchar(max)", "nvarchar(max)", "varbinary(max)", "text", "ntext", "image", "xml", "json", "vector(3)", "geography", "geometry"];

    /// <summary>Types that aren't: an argument is past its limit.</summary>
    private static readonly string[] Unsound = ["varchar(8001)", "decimal(9,10)", "datetime2(8)", "vector(1999)"];

    private static readonly string[] Collations = ["Latin1_General_100_BIN2", "Latin1_General_CI_AS", "database_default", "Latin1_General_100_CI_AS_SC_UTF8", "Latin1_General_100_CI_AS_SC", "Hindi_100_CI_AS", "Japanese_CI_AS"];

    private static readonly string[] Options = ["PAD_INDEX = ON", "FILLFACTOR = 70", "IGNORE_DUP_KEY = ON", "IGNORE_DUP_KEY = OFF", "STATISTICS_NORECOMPUTE = ON", "ALLOW_ROW_LOCKS = OFF", "ALLOW_PAGE_LOCKS = OFF", "OPTIMIZE_FOR_SEQUENTIAL_KEY = ON"];

    private readonly List<(string Name, List<(string Name, string Type, string Collate)> Columns, List<(bool Primary, List<int> Columns)> Keys)> made = [];

    /// <summary>What the tables are over: two alias types and a sequence.</summary>
    public static IReadOnlyList<string> Before { get; } = ["CREATE TYPE dbo.code FROM varchar(12) NOT NULL", "CREATE TYPE dbo.amount FROM decimal(9,0) NULL", "CREATE SEQUENCE dbo.tickets AS int"];

    /// <summary>The next table, <c>dbo.t0</c> first.</summary>
    public string Next()
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"t{made.Count}");
        var columns = new List<(string Name, string Type, string Collate)>();
        var keys = new List<(bool Primary, List<int> Columns)>();
        var parts = new List<string>();
        var count = Chance(3) ? 12 + random.Next(20) : 1 + random.Next(6);
        var notNull = new HashSet<int>();
        var hasIdentity = false;
        for (var i = 0; i < count; i++)
        {
            var type = Chance(1) ? Pick(Unsound) : Pick(Types);
            var column = string.Create(CultureInfo.InvariantCulture, $"c{i}");
            var said = Pick(["", " NULL", " NOT NULL", " NOT NULL", " NOT NULL", " NOT NULL"]);
            var isText = type.Contains("char", StringComparison.Ordinal) || type.Contains("text", StringComparison.Ordinal);
            var collate = isText && Chance(15) ? " COLLATE " + Pick(Collations) : Chance(1) ? " COLLATE Latin1_General_BIN2" : "";
            var isNumber = type.Contains("int", StringComparison.Ordinal) || type.Contains("decimal", StringComparison.Ordinal);
            var text = $"{column} {type}{collate}";
            if (Chance(hasIdentity ? 2 : 10) && (Chance(5) || type.Contains("int", StringComparison.Ordinal) || type is "dbo.amount" or "decimal(18,0)" or "decimal"))
            {
                hasIdentity = true;
                text += Pick([" IDENTITY", " IDENTITY(1, 1)", " IDENTITY(-3, 2)", " IDENTITY(255, -1)", " IDENTITY(1000000, 10) NOT FOR REPLICATION"]);
            }

            // A CHECK and a sequence's DEFAULT, in either order.
            string[] says = [Chance(8) && isNumber ? $" CHECK ({column} > 0)" : "", Chance(8) && isNumber ? " DEFAULT NEXT VALUE FOR dbo.tickets" : ""];
            text += said + (Chance(50) ? says[0] + says[1] : says[1] + says[0]);
            if (said == " NOT NULL")
                notNull.Add(i);
            if (Chance(5))
                text += type == "uniqueidentifier" ? " ROWGUIDCOL" : "";
            if (Chance(Unkeyed.Contains(type) ? 1 : 10))
            {
                var primary = !keys.Any(k => k.Primary) && Chance(said == " NOT NULL" ? 80 : 5);
                keys.Add((primary, [i]));
                text += Named("k", name) + (primary ? " PRIMARY KEY" : " UNIQUE") + Pick(["", "", " CLUSTERED", " NONCLUSTERED"]) + With(true);
            }

            if (Chance(3))
                text += $" INDEX {name}_x{i}";
            if (Chance(12) && Reference([type], [collate]) is { } reference)
                text += Named("f", name) + reference;
            columns.Add((column, type, collate));
            parts.Add(text);
        }

        for (var i = random.Next(3); i > 0; i--)
        {
            var over = Some(columns, Chance(3) ? 33 : 3, keyed: true);
            var listed = string.Join(", ", over.Select(c => columns[c].Name + Pick(["", " ASC", " DESC"])));
            if (Chance(40))
            {
                parts.Add($"INDEX {name}_i{i}{(Chance(30) ? " UNIQUE" : "")}{Pick(["", "", " CLUSTERED", " NONCLUSTERED"])} ({listed}){(Chance(30) ? $" INCLUDE ({string.Join(", ", Some(columns, 2, keyed: false).Select(c => columns[c].Name))})" : "")}{With(false)}");
            }
            else
            {
                var primary = !keys.Any(k => k.Primary) && Chance(over.All(notNull.Contains) ? 80 : 5);
                keys.Add((primary, over));
                parts.Add($"{Named("k", name).TrimStart()}{(primary ? " PRIMARY KEY" : " UNIQUE")}{Pick(["", "", " CLUSTERED", " NONCLUSTERED"])} ({listed}){With(true)}".TrimStart());
            }
        }

        if (Chance(20) && Some(columns, 2, keyed: true) is var own && Reference([.. own.Select(c => columns[c].Type)], [.. own.Select(c => columns[c].Collate)]) is { } both)
            parts.Add($"{Named("g", name).TrimStart()} FOREIGN KEY ({string.Join(", ", own.Select(c => columns[c].Name))}){both}".TrimStart());

        var after = Pick(["", "", "", " ON [PRIMARY]", " ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]"]);
        if (Chance(12))
        {
            var precision = Pick(["datetime2", "datetime2(3)", "datetime2(0)"]);
            var hidden = Pick(["", " HIDDEN"]);
            parts.Add($"valid_from {precision} GENERATED ALWAYS AS ROW START{hidden}{Pick(["", " NOT NULL"])}");
            parts.Add($"valid_to {(Chance(10) ? "datetime2(1)" : precision)} GENERATED ALWAYS AS ROW END{hidden} NOT NULL");
            parts.Add("PERIOD FOR SYSTEM_TIME (valid_from, valid_to)");
            after += Pick(["", " WITH (SYSTEM_VERSIONING = ON)", $" WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.{name}_history))"]);
        }

        made.Add((name, columns, keys));
        return $"CREATE TABLE dbo.{name} ({string.Join(", ", parts)}){after}";
    }

    /// <summary>A reference to a key of a table before this one, or of any columns of one, where one has the types.</summary>
    private string? Reference(IReadOnlyList<string> types, IReadOnlyList<string> collations)
    {
        var fitting = made.TakeLast(40).SelectMany(t => t.Keys, (t, k) => (t.Name, t.Columns, Key: k))
            .Where(t => t.Key.Columns.Count == types.Count && t.Key.Columns.Select((c, i) => t.Columns[c].Type == types[i] && (Chance(20) || t.Columns[c].Collate == collations[i])).All(same => same))
            .ToList();
        if (fitting.Count == 0)
            return null;
        var (name, columns, key) = fitting[random.Next(fitting.Count)];
        var listed = key.Primary && Chance(30) ? "" : $" ({string.Join(", ", key.Columns.Select(c => columns[c].Name))})";
        return $" REFERENCES {Pick(["dbo.", "dbo.", ""])}{name}{listed}{Pick(["", "", " ON DELETE CASCADE", " ON DELETE CASCADE ON UPDATE CASCADE", " ON DELETE SET NULL", " ON UPDATE SET NULL", " ON DELETE NO ACTION"])}";
    }

    /// <summary>A name now and then, which another table's constraint has too now and then.</summary>
    private string Named(string kind, string table) => Chance(30) ? $" CONSTRAINT {kind}_{(Chance(10) ? "same" : table)}_{random.Next(20)}" : "";

    private string With(bool unique) => Chance(20) ? $" WITH ({string.Join(", ", Options.Where(o => (unique || Chance(50)) && Chance(25)).DefaultIfEmpty("PAD_INDEX = OFF"))})" : "";

    /// <summary>Some of the columns, and seldom one that can't be in a key where they are for one.</summary>
    private List<int> Some(List<(string Name, string Type, string Collate)> columns, int most, bool keyed)
    {
        List<int> from = [.. Enumerable.Range(0, columns.Count).Where(c => !keyed || !Unkeyed.Contains(columns[c].Type) || Chance(3))];
        if (from.Count == 0)
            from.Add(0);
        return [.. from.OrderBy(_ => random.Next()).Take(1 + random.Next(Math.Min(from.Count, most)))];
    }

    private bool Chance(int percent) => random.Next(100) < percent;

    private string Pick(string[] from) => from[random.Next(from.Length)];
}
