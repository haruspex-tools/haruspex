namespace Haruspex.TestSupport;

/// <summary>
/// Faults of a table's definition, each alone, and which of two in one table SQL Server reports (observed at 100, 160 and 170 alike). One list for the
/// tests of what haruspex says and for those that ask a server.
/// </summary>
public static class TableFaults
{
    /// <summary>The stage in which the server goes through the keys, from the last to the first.</summary>
    private const int OfKeys = 6;

    /// <summary>The stage in which it makes the keys, in the same order, and finds one too long or a column that isn't there to include.</summary>
    private const int OfMadeKeys = 10;

    /// <summary>What makes another fault where two have it.</summary>
    private static readonly string[] Shared = ["PRIMARY KEY", " CLUSTERED", "IDENTITY", "(zz)", "char(8000)"];

    /// <summary>What the project creates before a table with a fault.</summary>
    public static IReadOnlyList<string> Before { get; } =
    [
        "CREATE TABLE dbo.par (k int NOT NULL PRIMARY KEY, n int NOT NULL)",
        "CREATE TABLE dbo.keyless (k int)",
        "CREATE TABLE dbo.taken (k int)",
        "CREATE TABLE dbo.word (v varchar(5) COLLATE Latin1_General_BIN2 NOT NULL PRIMARY KEY)",
    ];

    /// <summary>Every fault. A table's names must differ from every other's in a project, so each constraint's has a number for <c>#</c>.</summary>
    public static IReadOnlyList<TableFault> All { get; } =
    [
        new(131, 1, "a1 varchar(9000)") { IsUnsaid = true },
        new(183, 1, "a2 decimal(5,6)") { IsUnsaid = true },
        new(8150, 2, "b1 int NULL NOT NULL"),
        new(8150, 2, "b2 int NOT NULL NOT NULL"),
        new(8110, 3, "c1 int NOT NULL PRIMARY KEY, c2 int NOT NULL, PRIMARY KEY (c2)"),
        new(8112, 3, "c3 int NOT NULL UNIQUE CLUSTERED, c4 int NOT NULL UNIQUE CLUSTERED"),
        new(8112, 3, "c5 int, INDEX ic CLUSTERED (c5), INDEX id CLUSTERED (c5)"),
        new(8139, 3, "c6 int, c7 int, FOREIGN KEY (c6, c7) REFERENCES dbo.par (k)"),
        new(8147, 3, "c8 int IDENTITY NULL"),
        new(8168, 3, "c9 int CONSTRAINT x# CHECK (c9 > 1), d1 int CONSTRAINT x# UNIQUE"),
        new(8168, 3, "d2 int, INDEX ie (d2), INDEX ie (d2)"),
        new(8148, 3, "d3 int UNIQUE UNIQUE"),
        new(8148, 3, "d4 int CHECK (d4 > 1) CHECK (d4 > 2)"),
        new(2705, 4, "e1 int, e1 int"),
        new(2744, 4, "e2 int IDENTITY, e3 int IDENTITY"),
        new(2749, 4, "e4 varchar(5) IDENTITY"),
        new(2749, 4, "e5 decimal(9,2) IDENTITY"),
        new(2753, 4, "e0 int IDENTITY(1,0)"),
        new(2750, 4, "e6 decimal(40,2)"),
        new(2750, 4, "e7 float(54)"),
        new(2738, 4, "e8 rowversion, e9 rowversion"),
        new(447, 4, "f1 int COLLATE Latin1_General_BIN2"),
        new(447, 4, "f2 numeric(9) COLLATE Latin1_General_BIN2"),
        new(156, 1, "f3 decimal(9,2) COLLATE Latin1_General_BIN2") { IsUnsaid = true },
        new(529, 5, "g1 AS CAST(k AS date)"),
        new(468, 5, "g2 varchar(5) COLLATE Latin1_General_CI_AS, g3 varchar(5) COLLATE Latin1_General_CS_AS, g4 AS CASE WHEN g2 = g3 THEN 1 END"),
        new(8111, OfKeys, "h1 int NULL PRIMARY KEY"),
        new(1911, OfKeys, "UNIQUE (zz)"),
        new(1909, OfKeys, "h2 int, UNIQUE (h2, h2)"),
        new(1919, OfKeys, "h3 xml UNIQUE"),
        new(1919, OfKeys, "h4 varchar(max), INDEX ih (h4)"),
        new(1769, 8, "FOREIGN KEY (zz) REFERENCES dbo.par (k)"),
        new(1754, 8, "i1 int IDENTITY DEFAULT 1"),
        new(529, 8, "i2 int, CHECK (CAST(i2 AS date) = '2020-01-01')"),
        new(206, 8, "i3 date DEFAULT 1"),
        new(1752, 8, "i4 vector(3) DEFAULT NULL"),
        new(128, 1, "i5 int DEFAULT zz") { IsUnsaid = true },
        new(1755, 8, "i6 rowversion DEFAULT 1"),
        new(1701, 9, "j1 char(8000), j2 char(100)"),
        new(1701, 9, "j3 char(8000), j4 char(100), j5 int, INDEX ij CLUSTERED (j5)"),
        new(1975, 9, "j6 int PRIMARY KEY, j7 char(8000), j8 char(100)"),
        new(1975, 9, "j9 int UNIQUE CLUSTERED, j0 char(8000), jj char(100)"),
        new(1944, OfMadeKeys, "k1 char(1800) UNIQUE"),
        new(1911, OfMadeKeys, "INDEX iz (k) INCLUDE (zy)"),
        new(1911, OfMadeKeys, "k2 char(1800), INDEX iy (k2) INCLUDE (zy)"),
        new(2714, 11, "l1 int CONSTRAINT taken CHECK (l1 > 1)") { IsUnsaid = true },
        new(1767, 11, "l2 int REFERENCES dbo.gone (k)") { IsUnsaid = true },
        new(1770, 11, "l3 int REFERENCES dbo.par (zz)"),
        new(1773, 11, "l4 int REFERENCES dbo.keyless"),
        new(1776, 11, "l5 int REFERENCES dbo.par (n)"),
        new(1778, 11, "l6 bigint REFERENCES dbo.par (k)"),
        new(1753, 11, "l7 varchar(9) COLLATE Latin1_General_BIN2 REFERENCES dbo.word"),
        new(1757, 11, "l8 varchar(5) COLLATE Latin1_General_CI_AS REFERENCES dbo.word"),

        // Expressions' own that haruspex doesn't look for, some found as the text is parsed and some in the stage of their place.
        new(174, 1, "m1 AS LEN(k, k)") { IsUnsaid = true },
        new(195, 1, "CHECK (NO_SUCH(k) = 1)") { IsUnsaid = true },
        new(137, 1, "m2 int CHECK (m2 > @v)") { IsUnsaid = true },
        new(131, 1, "m3 AS CAST(k AS varchar(9000))") { IsUnsaid = true },
        new(207, 5, "m4 AS zz") { IsUnsaid = true },
        new(207, 8, "m5 int CHECK (zz > 1)") { IsUnsaid = true },
        new(243, 5, "m6 AS CAST(k AS no_such)") { IsUnsaid = true },
    ];

    /// <summary>
    /// The one of two faults the server reports, the first written before the second. A primary key is clustered where no other key is, and the clustered key
    /// is made before the others.
    /// </summary>
    /// <param name="first">The fault written first.</param>
    /// <param name="second">The one after it.</param>
    public static TableFault Reported(TableFault first, TableFault second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return first.Stage != second.Stage ? (first.Stage < second.Stage ? first : second)
            : first.Stage is not (OfKeys or OfMadeKeys) ? first
            : first.Sql.Contains("PRIMARY KEY", StringComparison.Ordinal) ? first
            : second;
    }

    /// <summary>
    /// Each two faults that a table can have beside each other, both ways round: not two with a primary key or a clustered one, or two identity columns, which make another
    /// fault between them, nor two rows that are too long, which make one.
    /// </summary>
    public static IEnumerable<(TableFault First, TableFault Second)> Pairs =>
        from first in All
        from second in All
        where !ReferenceEquals(first, second) && !Shared.Any(w => first.Sql.Contains(w, StringComparison.Ordinal) && second.Sql.Contains(w, StringComparison.Ordinal))
        select (first, second);

    /// <summary>
    /// Modules and types that hold the definition of a fault, for one a table type or variable may have, and the error the server gives each; null where it creates it. A table
    /// variable's is given in its place among the statements, over a missing table too, and a temporary table's not at all.
    /// </summary>
    /// <param name="fault">The fault.</param>
    /// <param name="name">What each is named, with its schema.</param>
    public static IReadOnlyList<(int? Error, string Sql)> Held(TableFault fault, string name)
    {
        ArgumentNullException.ThrowIfNull(fault);
        const string Own = "SELECT d.k FROM (SELECT 1 AS k, 1 + 1) AS d;";
        var definition = Definition(0, fault);
        var declared = $"DECLARE @x TABLE ({definition});";
        return
        [
            (fault.Error, $"CREATE PROCEDURE {name} AS BEGIN {declared} END"),
            (8155, $"CREATE PROCEDURE {name} AS BEGIN {Own} {declared} END"),
            (fault.Error, $"CREATE PROCEDURE {name} AS BEGIN {declared} {Own} END"),
            (fault.Error, $"CREATE PROCEDURE {name} AS BEGIN SELECT * FROM dbo.gone; {declared} END"),
            (fault.Error, $"CREATE PROCEDURE {name} AS BEGIN {declared} SELECT x.k FROM @x AS x CROSS JOIN dbo.gone; END"),
            (fault.Error, $"CREATE PROCEDURE {name} AS BEGIN IF 1 = 0 BEGIN {declared} END END"),
            (fault.Error, $"CREATE FUNCTION {name}() RETURNS @x TABLE ({definition}) AS BEGIN RETURN END"),
            (fault.Error, $"CREATE FUNCTION {name}() RETURNS @x TABLE ({definition}) AS BEGIN INSERT @x (k) {Own} RETURN END"),
            (fault.Error, $"CREATE TYPE {name} AS TABLE ({definition})"),
            (null, $"CREATE PROCEDURE {name} AS BEGIN CREATE TABLE #x ({definition}); END"),
        ];
    }

    /// <summary>A table named <paramref name="name"/> with the faults, and a sound column <c>k</c> before them.</summary>
    /// <param name="name">Its name, with its schema.</param>
    /// <param name="number">What tells its constraints' names from another table's.</param>
    /// <param name="faults">The faults.</param>
    public static string Table(string name, int number, params TableFault[] faults) => $"CREATE TABLE {name} ({Definition(number, faults)})";

    /// <summary>The columns and constraints of a table with the faults, and a sound column <c>k</c> before them.</summary>
    /// <param name="number">What tells its constraints' names from another table's.</param>
    /// <param name="faults">The faults.</param>
    public static string Definition(int number, params TableFault[] faults) =>
        "k int NOT NULL, " + string.Join(", ", faults.Select(f => f.Sql.Replace("#", number.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)));
}
