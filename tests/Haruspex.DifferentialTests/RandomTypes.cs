using System.Globalization;

namespace Haruspex.DifferentialTests;

#pragma warning disable CA5394 // The same seed gives the same types, which is the point; nothing here is secret.

/// <summary>
/// Alias types, table types and sequences made at random, near the edges of what SQL Server accepts: some it refuses, and most it creates.
/// Each is named after its place.
/// </summary>
/// <param name="random">Where the choices come from.</param>
internal sealed class RandomTypes(Random random)
{
    private static readonly string[] Types =
    [
        "int", "bigint", "smallint", "tinyint", "bit", "decimal(9,2)", "decimal(18,0)", "decimal", "numeric(38,38)", "money", "float", "real", "float(24)", "char(10)", "char(900)", "char(1701)", "varchar(20)",
        "varchar(8000)", "varchar(max)", "nchar(850)", "nvarchar(4000)", "nvarchar(max)", "binary(1700)", "varbinary(20)", "varbinary(max)", "date", "time(3)", "datetime", "datetime2", "datetimeoffset(2)",
        "uniqueidentifier", "rowversion", "text", "ntext", "image", "sql_variant", "sysname", "varchar", "nchar", "binary", "decimal(5,6)", "decimal(39,0)", "varchar(8001)", "time(8)", "float(54)",
        "xml", "json", "vector(3)", "geography", "hierarchyid", "dbo.whole", "dbo.whole", "dbo.words",
    ];

    private static readonly string[] Numbered = ["", " AS int", " AS bigint", " AS smallint", " AS tinyint", " AS tinyint", " AS decimal(3,0)", " AS numeric(18)", " AS decimal(9,2)", " AS dbo.whole", " AS dbo.words", " AS bit"];

    private static readonly string[] Numbers = ["0", "1", "-1", "2", "5", "-5", "7", "100", "-100", "255", "256", "999", "1000", "-32768", "32767", "32768", "2147483647", "-2147483649", "9223372036854775807", "-9223372036854775808"];

    private int made;

    /// <summary>What the types and sequences are over: two alias types.</summary>
    public static IReadOnlyList<string> Before { get; } = ["CREATE TYPE dbo.whole FROM int NOT NULL", "CREATE TYPE dbo.words FROM varchar(12)"];

    /// <summary>The next, <c>dbo.t0</c> first.</summary>
    public string Next()
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"dbo.t{made++}");
        return random.Next(4) switch
        {
            0 => $"CREATE TYPE {name} FROM {Pick(Types)}{Pick(["", " NULL", " NOT NULL"])}",
            1 => $"CREATE SEQUENCE {name}{Pick(Numbered)}{Clause("START WITH")}{Clause("INCREMENT BY")}{Clause("MINVALUE")}{Clause("MAXVALUE")}{Pick(["", "", " CYCLE", " NO CYCLE"])}{Pick(["", "", " NO CACHE", " CACHE", " CACHE 1", " CACHE 50", " CACHE 0"])}",
            _ => $"CREATE TYPE {name} AS TABLE ({string.Join(", ", Columns())})",
        };
    }

    private List<string> Columns()
    {
        var parts = new List<string>();
        var (count, primary) = (1 + random.Next(5), false);
        for (var i = 0; i < count; i++)
        {
            var type = Pick(Types);
            var text = $"c{i} {type}";
            if (type.Contains("char", StringComparison.Ordinal) && Chance(15))
                text += " COLLATE Latin1_General_100_BIN2";
            if (Chance(6))
                text += Pick([" IDENTITY", " IDENTITY(3, 2)", " IDENTITY(300, 0)"]);
            var says = Pick(["", " NULL", " NOT NULL", " NOT NULL"]);
            text += says;
            if (!primary && says == " NOT NULL" && Chance(25))
            {
                primary = true;
                text += " PRIMARY KEY" + Pick(["", " NONCLUSTERED", " WITH (IGNORE_DUP_KEY = ON)"]);
            }
            else if (Chance(8))
            {
                text += " UNIQUE" + Pick(["", " CLUSTERED"]);
            }

            if (Chance(8))
                text += Pick([" DEFAULT 1", " DEFAULT 'x'", " DEFAULT GETDATE()", " DEFAULT NULL"]);
            if (Chance(5))
                text += type == "uniqueidentifier" ? " ROWGUIDCOL" : "";
            if (Chance(6))
                text += Pick([$" CHECK (c{i} IS NOT NULL)", $" CHECK (c{i} > 1)", $" CHECK (LEN(c{i}) > 1)"]);
            parts.Add(text);
        }

        if (Chance(20))
            parts.Add(Pick(["k AS c0", "k AS c0 + 1", "k AS CAST(c0 AS varchar(20))", "k AS UPPER(c0)"]));
        for (var i = random.Next(3); i > 0; i--)
        {
            List<int> over = [.. Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(1 + random.Next(Math.Min(count, 3)))];
            var listed = string.Join(", ", over.Select(c => string.Create(CultureInfo.InvariantCulture, $"c{c}{Pick(["", " DESC"])}")));
            parts.Add(Pick([$"INDEX i{i} ({listed})", $"INDEX i{i} UNIQUE CLUSTERED ({listed})", $"INDEX i{i} UNIQUE ({listed}) WITH (IGNORE_DUP_KEY = ON)", $"INDEX i{Pick(["1", "2"])} ({listed}) INCLUDE (c0)", $"UNIQUE ({listed})", $"PRIMARY KEY ({listed})"]));
        }

        if (Chance(15))
            parts.Add(Pick(["CHECK (c0 > 1)", "CHECK (c0 = c0)"]));
        return parts;
    }

    private string Clause(string name) => Chance(35) ? $" {name} {Pick(Numbers)}" : "";

    private bool Chance(int percent) => random.Next(100) < percent;

    private string Pick(string[] from) => from[random.Next(from.Length)];
}
