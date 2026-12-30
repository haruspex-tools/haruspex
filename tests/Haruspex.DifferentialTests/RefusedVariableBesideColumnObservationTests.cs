using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A variable set beside a column it can't hold, <c>UPDATE … SET @v = c = e</c> (425, 426, 549), refuses the module through a view, an inline function, a CTE or a derived table as it does on
/// the table, and before anything else that is wrong in the <c>SET</c> (docs/decisions/0292).
/// </summary>
public class RefusedVariableBesideColumnObservationTests(SqlServerFixture server)
{
    private const string Date = "CAST('2020-01-01' AS date)";

    private const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, s varchar(9) NULL, l varchar(9) COLLATE Latin1_General_BIN2 NULL, c AS v + 1);
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL);
        GO
        CREATE VIEW dbo.plain AS SELECT id, v, w, s, c FROM dbo.k;
        GO
        CREATE VIEW dbo.lone AS SELECT id, l FROM dbo.k;
        GO
        CREATE VIEW dbo.nested AS SELECT * FROM dbo.plain;
        GO
        CREATE VIEW dbo.joined AS SELECT k.*, o.z FROM dbo.k AS k JOIN dbo.o AS o ON o.id = k.id;
        GO
        CREATE VIEW dbo.instead AS SELECT id, v, w, s, c FROM dbo.k;
        GO
        CREATE TRIGGER dbo.instead_u ON dbo.instead INSTEAD OF UPDATE AS RETURN;
        GO
        CREATE FUNCTION dbo.of_z (@z int) RETURNS TABLE AS RETURN (SELECT id, v, w, s, c FROM dbo.k WHERE w = @z);
        """;

    /// <summary>What each <c>SET</c>, <c>{0}</c>, is written through.</summary>
    private static readonly string[] Writes =
    [
        "UPDATE dbo.k {0}", "UPDATE dbo.plain {0}", "UPDATE dbo.nested {0}", "UPDATE dbo.joined {0}", "UPDATE dbo.instead {0}", "UPDATE dbo.of_z(1) {0}",
        "UPDATE q {0} FROM dbo.plain AS q JOIN dbo.o AS o ON o.id = q.id", "WITH q AS (SELECT * FROM dbo.k) UPDATE q {0}", "UPDATE q {0} FROM (SELECT * FROM dbo.k) AS q",
    ];

    /// <summary>A variable beside a column alone: held, of another type (425), too short (426) and of another collation (549).</summary>
    private static readonly string[] Alone = ["@i = v = 1", "@i = v += 1", "@s = s = 'a', w = 1", "@b = v = 1", "@b = v += 1", "@s = s = 'a'", "@short = s = 'a'", "@n = s = 'a'"];

    /// <summary>One the variable can't hold, before and after each other fault a <c>SET</c> may have.</summary>
    private static readonly string[] Among =
        [.. new[] { "w = 1", $"w = {Date}", $"w += {Date}", "w &= 1.5", $"w = (SELECT 1 + {Date})", "w = 1, w = 2", "c = 1", $"@i = {Date}", $"@i += {Date}", "@short = s = 'a'" }.SelectMany(o => new[] { $"{o}, @b = v = 1", $"@b = v = 1, {o}" })];

    private static readonly string[] OfTwo = ["@b = v = 1, z = 1", "z = 1, @b = v = 1", "@i = v = 1, z = 1", "@b = z = 1", $"z = {Date}, @b = v = 1"];

    /// <summary>Writes of a column of another collation than the database's (549), which no view here lists beside one of the database's own.</summary>
    private static readonly string[] OfAnotherCollation =
        ["UPDATE dbo.k SET @s = l = 'a'", "UPDATE dbo.lone SET @s = l = 'a'", "UPDATE dbo.joined SET @s = l = 'a'", "WITH q AS (SELECT * FROM dbo.k) UPDATE q SET @s = l = 'a'", $"UPDATE dbo.lone SET id = {Date}, @s = l = 'a'"];

    private static readonly string[] Tables = ["k", "plain", "joined"];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_variable_that_can_not_hold_a_column_is_refused_through_another_source_before_the_rest_of_the_set(int level) =>
        await RefusedModules.Compared(
            server,
            Schema,
            [
                .. Alone.Concat(Among).SelectMany(s => Writes.Select(w => Declared + w.Replace("{0}", "SET " + s, StringComparison.Ordinal))),

                // Beside a column of another table, for which the server reads nothing else of the SET.
                .. OfTwo.Select(s => $"{Declared}UPDATE dbo.joined SET {s}"),

                .. OfAnotherCollation.Select(w => Declared + w),

                // The rest of the statement comes before the SET, but for its OUTPUT.
                .. Tables.SelectMany(t => new[] { $"{Declared}UPDATE dbo.{t} SET @b = v = 1 WHERE v = {Date}", $"{Declared}UPDATE dbo.{t} SET @b = v = 1 OUTPUT inserted.v + {Date} AS z" }),
            ],
            level,
            least: 20,
            NotLookedFor);

    private const string Declared = "DECLARE @i int, @b bigint, @s varchar(9), @short varchar(5), @n nvarchar(9); ";

    /// <summary>What a write of columns of two tables, or through a derived table that takes none, is refused for (4405), and a computed column (271).</summary>
    private static readonly string[] NotLookedFor = ["4405", "271"];
}
