using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A compound assignment to a column, <c>SET c op= e</c>, whose operator doesn't take the two types refuses the module through a view, an inline function, a CTE or a derived table as it
/// does on the table (docs/decisions/0292). What each operator takes is observed in <see cref="OperandPairGridTests"/>.
/// </summary>
public class RefusedColumnOperatorObservationTests(SqlServerFixture server)
{
    private const string Date = "CAST('2020-01-01' AS date)";

    /// <summary>The columns of the table, by the type each is named after.</summary>
    private const string Columns = "i, f, d, dt, s, x, b, sv, rv";

    private const string Schema = $"""
        CREATE TYPE dbo.day FROM date;
        GO
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, i int NULL, f float NULL, d dbo.day NULL, dt datetime NULL, s varchar(9) NULL, x xml NULL, b varbinary(9) NULL, sv sql_variant NULL, rv rowversion);
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, z int NULL, y date NULL);
        GO
        CREATE VIEW dbo.plain AS SELECT id, {Columns} FROM dbo.t;
        GO
        CREATE VIEW dbo.nested AS SELECT * FROM dbo.plain;
        GO
        CREATE VIEW dbo.joined AS SELECT t.*, o.z, o.y FROM dbo.t AS t JOIN dbo.o AS o ON o.id = t.id;
        GO
        CREATE VIEW dbo.instead AS SELECT id, {Columns} FROM dbo.t;
        GO
        CREATE TRIGGER dbo.instead_u ON dbo.instead INSTEAD OF UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.swapped (id, i, d) AS SELECT id, d, i FROM dbo.t;
        GO
        CREATE VIEW dbo.once AS SELECT DISTINCT id, i, d FROM dbo.t;
        GO
        CREATE VIEW dbo.made AS SELECT id, i + 0 AS i, d FROM dbo.t;
        GO
        CREATE FUNCTION dbo.of_z (@z int) RETURNS TABLE AS RETURN (SELECT id, {Columns} FROM dbo.t WHERE i = @z);
        """;

    private static readonly string[] Operators = ["+=", "-=", "*=", "%=", "&="];

    /// <summary>Values each operator takes beside some of the columns and not beside others.</summary>
    private static readonly string[] Values = ["1", "1.5", "'a'", "CAST(1 AS float)", Date, "GETDATE()", "CAST('<a/>' AS xml)", "0x01"];

    /// <summary>What each assignment is written through: <c>{0}</c> is the <c>SET</c>.</summary>
    private static readonly string[] Writes =
    [
        "UPDATE dbo.t {0}", "UPDATE dbo.plain {0}", "UPDATE dbo.nested {0}", "UPDATE dbo.joined {0}", "UPDATE dbo.instead {0}", "UPDATE dbo.of_z(1) {0}", "UPDATE q {0} FROM dbo.plain AS q JOIN dbo.o AS o ON o.id = q.id",
        "WITH q AS (SELECT * FROM dbo.t) UPDATE q {0}", "UPDATE q {0} FROM (SELECT * FROM dbo.t) AS q", "MERGE dbo.t AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE {0};",
        "MERGE dbo.plain AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE {0};", "WITH w AS (SELECT * FROM dbo.nested) MERGE w AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE {0};",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_operator_that_does_not_take_a_column_is_refused_through_another_source_as_on_the_table(int level) =>
        await RefusedModules.Compared(
            server,
            Schema,
            [.. Columns.Split(", ").SelectMany(c => Operators.SelectMany(o => Values.Select(v => $"SET {c} {o} {v}"))).Where(s => !IsUnsaid(s)).SelectMany(s => Writes.Select(w => w.Replace("{0}", s, StringComparison.Ordinal)))],
            level,
            least: 800,
            RowversionStored);

    /// <summary>What storing a value in a <c>rowversion</c> column gives where its operator takes the value, which haruspex doesn't look for.</summary>
    private const string RowversionStored = "272";

    /// <summary>What a write of columns of two tables gives, which haruspex doesn't look for.</summary>
    private const string OfTwoTables = "4405";

    /// <summary>A date added to binary data or taken from it, whose 257 haruspex says nothing of on a table either.</summary>
    private static bool IsUnsaid(string set) => set is "SET b += GETDATE()" or "SET b -= GETDATE()" or "SET rv += GETDATE()" or "SET rv -= GETDATE()";

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_operator_is_read_only_where_the_column_can_be_written_and_is_refused_in_its_place_among_other_faults(int level) =>
        await RefusedModules.Compared(
            server,
            Schema,
            [
                // By another name the view gives, the column is the one underneath.
                $"UPDATE dbo.swapped SET d += {Date}", $"UPDATE dbo.swapped SET i += {Date}", "UPDATE dbo.swapped SET i += 1", "UPDATE dbo.swapped SET d += 1",

                // Through what takes no write, and beside a column of another table, an UPDATE's SET isn't read.
                $"UPDATE dbo.once SET i += {Date}", $"UPDATE dbo.made SET i += {Date}", "UPDATE dbo.made SET d += 1, i = 1", $"UPDATE dbo.joined SET i += {Date}, z = 1", $"UPDATE dbo.joined SET z = 1, i += {Date}",
                $"UPDATE dbo.joined SET z += {Date}", $"MERGE dbo.joined AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET i += {Date}, z = 1;",

                // The first of two faults in a SET is the one given, whichever source it is through.
                $"UPDATE dbo.plain SET i &= 1.5, f += {Date}", $"UPDATE dbo.plain SET f += {Date}, i &= 1.5", $"UPDATE dbo.plain SET i = {Date}, i &= 1.5", "UPDATE dbo.plain SET i = 1, i &= 1.5", $"UPDATE dbo.plain SET i &= 1.5 WHERE i = {Date}",
                $"UPDATE dbo.plain SET i &= 1.5 OUTPUT inserted.i + {Date} AS z", "UPDATE dbo.plain SET rv &= 'a', i = 1", "UPDATE dbo.t SET rv &= 'a', i = 1", $"UPDATE dbo.t SET rv += CAST(1 AS float), i += {Date}",
            ],
            level,
            least: 4,
            OfTwoTables);
}
