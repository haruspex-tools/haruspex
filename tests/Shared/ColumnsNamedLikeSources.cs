namespace Haruspex.TestSupport;

/// <summary>
/// What SQL Server does with <c>g.STSrid</c> where <c>g</c> names a source that has no such column: it looks for a column <c>g</c> of any source in scope, and reads
/// that one's property or calls its method. One list for the test of what haruspex says and for the one that asks a server.
/// </summary>
public static class ColumnsNamedLikeSources
{
    /// <summary>The CLR type, whose assembly the server's test makes.</summary>
    public const string Spot = "CREATE TYPE dbo.spot EXTERNAL NAME Shelf.Spot";

    /// <summary>The project, but for a column of the CLR type.</summary>
    public static IReadOnlyList<string> Before { get; } =
    [
        "CREATE TYPE dbo.num FROM int",
        "CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL)",
        "CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, z int NULL)",
        """
        CREATE TABLE dbo.m (id int NOT NULL PRIMARY KEY, n int NULL, al dbo.num NULL, v sql_variant NULL, g geometry NULL, ge geography NULL, h hierarchyid NULL, x xml NULL,
            c AS g.STBuffer(1), upper_n AS n + 1)
        """,
        "CREATE VIEW dbo.vm AS SELECT id, g, n FROM dbo.m",
        "CREATE SYNONYM dbo.sm FOR dbo.m",
        "CREATE FUNCTION dbo.tvf () RETURNS TABLE AS RETURN SELECT id, g FROM dbo.m",
    ];

    /// <summary>The table with a column of the CLR type.</summary>
    public const string Spotted = "CREATE TABLE dbo.spotted (id int NOT NULL PRIMARY KEY, s dbo.spot NULL)";

    /// <summary>Every statement.</summary>
    public static IReadOnlyList<ColumnNamedLikeSource> All { get; } =
    [
        // Read as the property or method of the column, of the query around or of the same FROM.
        new(null, Exists("g", "g.STSrid = 1")),
        new(null, Exists("g", "g.STArea() = 1")),
        new(null, Exists("ge", "ge.Lat = 1")),
        new(null, Exists("h", "h.GetLevel() = 1")),
        new(null, Exists("x", "x.exist('/a') = 1")),
        new(null, Exists("x", "x.value('(/a)[1]', 'int') = 1")),
        new(null, Exists("c", "c.STSrid = 1")),
        new(null, "SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS a WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1))"),
        new(null, "SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM dbo.g WHERE g.STSrid = 1)"),
        new(null, "SELECT g.id FROM dbo.m AS g WHERE g.STSrid = 1"),
        new(null, "SELECT g.STSrid AS y FROM dbo.o AS g CROSS JOIN dbo.m AS m"),
        new(null, "SELECT COUNT(g.STSrid) AS y FROM dbo.o AS g CROSS JOIN dbo.m AS m"),
        new(null, "SELECT g.id FROM dbo.o AS g JOIN dbo.m AS m ON g.STSrid = 1"),
        new(null, "SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.m AS m ORDER BY g.STSrid"),
        new(null, "SELECT COUNT(*) AS y FROM dbo.o AS g CROSS JOIN dbo.m AS m GROUP BY g.STSrid"),
        new(null, "UPDATE g SET z = 1 FROM dbo.o AS g JOIN dbo.m AS m ON m.id = g.id WHERE g.STSrid = 1"),
        new(null, "UPDATE m SET n = g.STSrid FROM dbo.m AS m JOIN dbo.o AS g ON g.id = m.id"),
        new(null, "DELETE m FROM dbo.m AS m JOIN dbo.o AS g ON g.STSrid = 1"),
        new(null, "DECLARE @i int; SELECT @i = g.STSrid FROM dbo.o AS g CROSS JOIN dbo.m AS m"),
        new(null, "IF EXISTS (SELECT 1 FROM dbo.o AS g CROSS JOIN dbo.m AS m WHERE g.STSrid = 1) SELECT 1 AS y"),

        // Whatever the two sources are.
        new(null, "DECLARE @t TABLE (id int, g geometry); SELECT t.id FROM @t AS t WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),
        new(null, "DECLARE @o TABLE (id int); SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM @o AS g WHERE g.STSrid = 1)"),
        new(null, "CREATE TABLE #t (id int, g geometry); SELECT t.id FROM #t AS t WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),
        new(null, "CREATE TABLE #o (id int); SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM #o AS g WHERE g.STSrid = 1)"),
        new(null, "SELECT d.id FROM (SELECT id, g FROM dbo.m) AS d WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),
        new(null, "WITH q AS (SELECT id, g FROM dbo.m) SELECT g.id FROM dbo.o AS g JOIN q ON g.STSrid = 1"),
        new(null, "SELECT g.id FROM dbo.o AS g JOIN (VALUES (1, geometry::Point(1, 1, 0))) AS w (id, g) ON g.STSrid = 1"),
        new(null, "SELECT m.id FROM dbo.vm AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),
        new(null, "SELECT m.id FROM dbo.sm AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),
        new(null, "SELECT m.id FROM dbo.tvf() AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS g WHERE g.STSrid = 1)"),

        // An alias that is a schema's name makes a table's full name a column's.
        new(null, "SELECT 1 AS y FROM dbo.g JOIN dbo.m AS dbo ON dbo.id = g.id WHERE dbo.g.STSrid = 1"),
        new(null, "SELECT 1 AS y FROM dbo.m AS dbo WHERE EXISTS (SELECT 1 FROM dbo.g WHERE dbo.g.STSrid = 1)"),
        new(207, "SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM dbo.g WHERE dbo.g.STSrid = 1)") { IsWarnedOf = true },
        new(207, "SELECT 1 AS y FROM dbo.o JOIN dbo.m AS dbo ON dbo.id = o.id WHERE dbo.o.STSrid = 1") { IsWarnedOf = true },

        // A CLR type of the project's own.
        new(null, "SELECT m.id FROM dbo.spotted AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS s WHERE s.Rank = 1)"),
        new(null, "SELECT m.id FROM dbo.spotted AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS s WHERE s.Twice() = 1)"),
        new(6592, "SELECT m.id FROM dbo.spotted AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS s WHERE s.rank = 1)"),

        // Refused, but for the type, which hasn't the member.
        new(6592, Exists("g", "g.nope = 1")),
        new(6592, Exists("ge", "ge.lat = 1")),
        new(6506, Exists("g", "g.nope() = 1")),
        new(227, Exists("x", "x.nope = 1")),

        // Names that differ in case.
        new(null, Exists("G", "G.STSrid = 1")) { ErrorByCase = 207 },
        new(null, Exists("G", "g.STSrid = 1")),

        // Refused for the column: there is none of the source's name in scope, or its type has no members.
        new(207, Exists("n", "n.STSrid = 1")) { IsWarnedOf = true },
        new(207, Exists("al", "al.STSrid = 1")) { IsWarnedOf = true },
        new(207, Exists("v", "v.STSrid = 1")) { IsWarnedOf = true },
        new(207, Exists("q", "q.STSrid = 1")) { IsWarnedOf = true },
        new(207, "SELECT g.id FROM dbo.o AS g WHERE g.STSrid = 1 AND EXISTS (SELECT 1 FROM dbo.m AS m)") { IsWarnedOf = true },
        new(207, "SELECT m.id, m.g AS q FROM dbo.o AS q JOIN dbo.m AS m ON q.id = m.id ORDER BY q.STSrid") { IsWarnedOf = true },
        new(207, "DECLARE @t TABLE (id int, z int); SELECT t.id FROM @t AS t WHERE EXISTS (SELECT 1 FROM dbo.o AS z WHERE z.STSrid = 1)") { IsWarnedOf = true },
        new(207, "DELETE dbo.g WHERE g.STSrid = 1") { IsWarnedOf = true },

        // Refused for the column too, but haruspex doesn't know what type the column of the source's name has.
        new(207, Exists("upper_n", "upper_n.STSrid = 1")),
        new(207, "SELECT m.id FROM dbo.vm AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS n WHERE n.STSrid = 1)"),
    ];

    private static string Exists(string alias, string condition) => $"SELECT m.id FROM dbo.m AS m WHERE EXISTS (SELECT 1 FROM dbo.o AS {alias} WHERE {condition})";
}
