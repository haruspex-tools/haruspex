namespace Haruspex.TestSupport;

/// <summary>Types and sequences SQL Server creates and refuses, at every compatibility level alike (observed at 100, 160 and 170).</summary>
public static class TypeForms
{
    /// <summary>Alias types.</summary>
    public static IReadOnlyList<TableForm> Aliases { get; } =
    [
        new(null, "CREATE TYPE dbo.t FROM int"),
        new(null, "CREATE TYPE dbo.t FROM decimal(9,2) NOT NULL"),
        new(null, "CREATE TYPE dbo.t FROM decimal"),
        new(null, "CREATE TYPE dbo.t FROM varchar(20) NULL"),
        new(null, "CREATE TYPE dbo.t FROM nvarchar(max)"),
        new(null, "CREATE TYPE dbo.t FROM varbinary(max)"),
        new(null, "CREATE TYPE dbo.t FROM time"),
        new(null, "CREATE TYPE dbo.t FROM datetimeoffset(3)"),
        new(null, "CREATE TYPE dbo.t FROM sql_variant"),
        new(null, "CREATE TYPE dbo.t FROM text"),
        new(null, "CREATE TYPE dbo.t FROM uniqueidentifier"),
        new(2724, "CREATE TYPE dbo.t FROM varchar"),
        new(2724, "CREATE TYPE dbo.t FROM char"),
        new(2724, "CREATE TYPE dbo.t FROM binary"),
        new(131, "CREATE TYPE dbo.t FROM varchar(8001)"),
        new(2717, "CREATE TYPE dbo.t FROM nvarchar(4001)"),
        new(1002, "CREATE TYPE dbo.t FROM datetime2(9)"),
        new(2750, "CREATE TYPE dbo.t FROM float(60)"),
        new(222, "CREATE TYPE dbo.t FROM rowversion"),
        new(222, "CREATE TYPE dbo.t FROM sysname"),
        new(222, "CREATE TYPE dbo.t FROM geography"),
        new(222, "CREATE TYPE dbo.t FROM hierarchyid"),
        new(222, "CREATE TYPE dbo.t FROM dbo.u", "CREATE TYPE dbo.u FROM int"),
        new(15226, "CREATE TYPE dbo.t FROM xml"),
        new(13657, "CREATE TYPE dbo.t FROM json"),
        new(42212, "CREATE TYPE dbo.t FROM vector(3)"),
        new(219, "CREATE TYPE dbo.money FROM int"),
        new(2760, "CREATE TYPE nos.t FROM int"),
        new(2724, "CREATE TYPE dbo.t FROM nvarchar"),
        new(2724, "CREATE TYPE dbo.t FROM varbinary"),
        new(131, "CREATE TYPE dbo.t FROM nchar(8001)"),
        new(2717, "CREATE TYPE dbo.t FROM nchar(4001)"),
        new(131, "CREATE TYPE dbo.t FROM varbinary(8001)"),
        new(131, "CREATE TYPE dbo.t FROM binary(8001)"),
        new(2717, "CREATE TYPE dbo.t FROM decimal(39,0)"),
        new(2717, "CREATE TYPE dbo.t FROM decimal(39,40)"),
        new(2717, "CREATE TYPE dbo.t FROM numeric(39,0)"),
        new(2750, "CREATE TYPE dbo.t FROM numeric(39)"),
        new(2750, "CREATE TYPE dbo.t FROM decimal(1000)"),
        new(131, "CREATE TYPE dbo.t FROM decimal(70000)"),
        new(192, "CREATE TYPE dbo.t FROM decimal(5,6)"),
        new(1001, "CREATE TYPE dbo.t FROM varchar(0)"),
        new(2717, "CREATE TYPE dbo.t FROM vector(1999)"),
    ];

    /// <summary>Table types: what a table takes and a type doesn't, and the other way round.</summary>
    public static IReadOnlyList<TableForm> Tables { get; } =
    [
        new(null, "CREATE TYPE dbo.t AS TABLE (k int)"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int)", "CREATE TABLE dbo.t (k int)"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int IDENTITY(5,5) NOT NULL PRIMARY KEY, v varchar(10) COLLATE Latin1_General_BIN2 UNIQUE)"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int NOT NULL, v int NOT NULL, PRIMARY KEY NONCLUSTERED (k DESC, v), INDEX i UNIQUE CLUSTERED (v))"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int, v int, INDEX i (k) INCLUDE (v))"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int NOT NULL PRIMARY KEY WITH (IGNORE_DUP_KEY = ON))"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int DEFAULT 1, d datetime2 DEFAULT GETDATE(), c AS k + 1, CHECK (k > 1))"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int CHECK (k > 1), r rowversion, s sysname, u uniqueidentifier ROWGUIDCOL)"),
        new(null, "CREATE TYPE dbo.t AS TABLE (k int, CHECK (k > 1), v int)") { IsDoubted = true },
        new(null, "CREATE TYPE dbo.t AS TABLE (k int, v AS k + 1 PERSISTED)") { IsDoubted = true },
        new(null, "CREATE TYPE dbo.t AS TABLE (k int, INDEX i (k) WHERE k > 1)") { IsDoubted = true },
        new(null, "CREATE TYPE dbo.t AS TABLE (k dbo.u)", "CREATE TYPE dbo.u FROM int"),
        new(131, "CREATE TYPE dbo.t AS TABLE (k varchar(9000))"),
        new(1701, "CREATE TYPE dbo.t AS TABLE (a char(8000), b char(54))"),
        new(8168, "CREATE TYPE dbo.t AS TABLE (a int, b int, INDEX i (a), INDEX i (b))"),
        new(1916, "CREATE TYPE dbo.t AS TABLE (k int, INDEX i (k) WITH (IGNORE_DUP_KEY = ON))"),
        new(35310, "CREATE TYPE dbo.t AS TABLE (k int, INDEX i CLUSTERED COLUMNSTORE)"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (k int, c AS dbo.f(k))", "CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a END"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (k int CHECK (dbo.f(k) > 1))", "CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a END"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h hierarchyid, c AS h)"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h geography, c AS DATALENGTH(h))"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h geometry CHECK (h IS NOT NULL))"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h hierarchyid DEFAULT NULL)"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h hierarchyid DEFAULT 0x58)"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (h geography DEFAULT 'POINT(1 2)')"),
        new(2785, "CREATE TYPE dbo.t AS TABLE (k int, c AS CAST(NULL AS hierarchyid))"),
        new(null, "CREATE TYPE dbo.t AS TABLE (h hierarchyid, x xml, c AS x)"),
        new(11719, "CREATE TYPE dbo.t AS TABLE (k int DEFAULT (NEXT VALUE FOR dbo.s))", "CREATE SEQUENCE dbo.s"),
        new(2715, "CREATE TYPE dbo.t AS TABLE (k dbo.gone)"),
        new(156, "CREATE TYPE dbo.t AS TABLE (k int NOT NULL, CONSTRAINT p PRIMARY KEY (k))") { IsUnread = true },
        new(156, "CREATE TYPE dbo.t AS TABLE (k int REFERENCES dbo.par (k))", "CREATE TABLE dbo.par (k int NOT NULL PRIMARY KEY)") { IsUnread = true },
        new(156, "CREATE TYPE dbo.t AS TABLE (k int NOT NULL PRIMARY KEY ON [PRIMARY])") { IsUnread = true },
        new(155, "CREATE TYPE dbo.t AS TABLE (k int NOT NULL PRIMARY KEY WITH (FILLFACTOR = 80))") { IsUnread = true },
        new(102, "CREATE TYPE dbo.t AS TABLE (k int SPARSE NULL)") { IsUnread = true },
        new(102, "CREATE TYPE dbo.t AS TABLE (k int IDENTITY(1,1) NOT FOR REPLICATION)") { IsUnread = true },
        new(219, "CREATE TYPE dbo.date AS TABLE (k int)"),
        new(2760, "CREATE TYPE nos.t AS TABLE (k int)"),
    ];

    /// <summary>Sequences.</summary>
    public static IReadOnlyList<TableForm> Sequences { get; } =
    [
        new(null, "CREATE SEQUENCE dbo.t"),
        new(null, "CREATE SEQUENCE dbo.t AS int START WITH 5 INCREMENT BY 2 MINVALUE 1 MAXVALUE 100 CYCLE CACHE 10"),
        new(null, "CREATE SEQUENCE dbo.t INCREMENT BY -1 NO MINVALUE NO MAXVALUE NO CYCLE NO CACHE"),
        new(null, "CREATE SEQUENCE dbo.t AS decimal(5,0) INCREMENT BY 70000"),
        new(null, "CREATE SEQUENCE dbo.t AS decimal(3,0) START WITH 999 MINVALUE -999"),
        new(null, "CREATE SEQUENCE dbo.t AS tinyint INCREMENT BY 255"),
        new(null, "CREATE SEQUENCE dbo.t AS smallint INCREMENT BY -32768"),
        new(null, "CREATE SEQUENCE dbo.t AS tinyint MINVALUE 5 MAXVALUE 7 INCREMENT BY 2"),
        new(null, "CREATE SEQUENCE dbo.t AS dbo.u START WITH 5", "CREATE TYPE dbo.u FROM int"),
        new(11702, "CREATE SEQUENCE dbo.t AS decimal(9,2)"),
        new(11702, "CREATE SEQUENCE dbo.t AS bit"),
        new(11702, "CREATE SEQUENCE dbo.t AS money"),
        new(11702, "CREATE SEQUENCE dbo.t AS varchar(9)"),
        new(11702, "CREATE SEQUENCE dbo.t AS dbo.u", "CREATE TYPE dbo.u FROM varchar(9)"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint START WITH 256"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint INCREMENT BY -1"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint MAXVALUE 300"),
        new(11708, "CREATE SEQUENCE dbo.t START WITH 1.0"),
        new(11700, "CREATE SEQUENCE dbo.t INCREMENT BY 0"),
        new(11703, "CREATE SEQUENCE dbo.t START WITH 5 MINVALUE 6"),
        new(11703, "CREATE SEQUENCE dbo.t START WITH 5 MAXVALUE 4"),
        new(11705, "CREATE SEQUENCE dbo.t MINVALUE 5 MAXVALUE 5"),
        new(11701, "CREATE SEQUENCE dbo.t AS tinyint MINVALUE 5 MAXVALUE 7 INCREMENT BY 3"),
        new(11706, "CREATE SEQUENCE dbo.t CACHE 0"),
        new(11712, "CREATE SEQUENCE dbo.t START WITH 1 START WITH 2") { IsUnread = true },
        new(2714, "CREATE SEQUENCE dbo.t", "CREATE TABLE dbo.t (k int)") { IsUnread = true },
        new(2760, "CREATE SEQUENCE nos.t"),

        // Of two faults: its type, a step of 0, a number its type doesn't hold, its bounds, its step and its start.
        new(11702, "CREATE SEQUENCE dbo.t AS bit INCREMENT BY 0"),
        new(11700, "CREATE SEQUENCE dbo.t AS tinyint START WITH 256 INCREMENT BY 0"),
        new(11700, "CREATE SEQUENCE dbo.t INCREMENT BY 0 MINVALUE 5 MAXVALUE 5"),
        new(11705, "CREATE SEQUENCE dbo.t AS tinyint START WITH 256 MINVALUE 5 MAXVALUE 5"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint MINVALUE 256 MAXVALUE 5"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint INCREMENT BY -1 MINVALUE 5 MAXVALUE 5"),
        new(11701, "CREATE SEQUENCE dbo.t AS tinyint START WITH 300 INCREMENT BY 5 MINVALUE 1 MAXVALUE 3"),
        new(11708, "CREATE SEQUENCE dbo.t AS tinyint START WITH 300 MINVALUE 1 MAXVALUE 100"),
        new(11705, "CREATE SEQUENCE dbo.t START WITH 9 MINVALUE 7 MAXVALUE 5 INCREMENT BY 30"),
        new(11701, "CREATE SEQUENCE dbo.t START WITH 4 MINVALUE 5 MAXVALUE 7 INCREMENT BY 3"),
        new(null, "CREATE SEQUENCE dbo.t AS smallint INCREMENT BY -1"),
        new(null, "CREATE SEQUENCE dbo.t MINVALUE 5 MAXVALUE 6 INCREMENT BY 1"),
    ];

    /// <summary>Every form.</summary>
    public static IReadOnlyList<TableForm> All => [.. Aliases, .. Tables, .. Sequences];

    /// <summary>What shows whether haruspex takes a type or sequence as created: a table over it, or none, and a procedure with an error of its own.</summary>
    /// <param name="sql">The type or sequence.</param>
    /// <param name="number">What ends the names of the table and procedure, where there are several.</param>
    /// <returns>
    /// A table with a column of an alias type, or a <c>DEFAULT</c> that draws from a sequence, and a procedure over it; or a procedure with a
    /// parameter of a table type.
    /// </returns>
    public static (string? Table, string Procedure) Over(string sql, string number = "")
    {
        ArgumentNullException.ThrowIfNull(sql);
        var name = sql.Split(' ')[2];
        if (sql.Contains(" AS TABLE ", StringComparison.Ordinal))
            return (null, $"CREATE PROCEDURE dbo.r{number} @p {name} READONLY AS SELECT 5 AS z FROM (SELECT 1) AS d");
        var column = sql.StartsWith("CREATE SEQUENCE", StringComparison.Ordinal) ? $"bigint DEFAULT (NEXT VALUE FOR {name})" : name;
        return ($"CREATE TABLE dbo.q{number} (a {column})", $"CREATE PROCEDURE dbo.r{number} AS SELECT 5 AS z FROM dbo.q{number} AS q CROSS JOIN (SELECT 1) AS d");
    }
}
