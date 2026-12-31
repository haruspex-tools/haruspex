namespace Haruspex.DifferentialTests;

// What a statement in one body that makes or takes away a name does to a name another body reads: the rule NameChange and
// SchemaNames.Resolve follow. A body's name without a schema is looked for in its schema and then dbo when it runs, so a body
// that runs before it, in any order, decides which object it reads.
public partial class BindingObservationTests
{
    /// <summary><see cref="Everywhere"/>, with obs_other able to make, drop and rename in any schema.</summary>
    private static readonly string[] EverywhereOwned = [.. Everywhere, "ALTER ROLE db_owner ADD MEMBER obs_other;"];

    [Theory]
    [InlineData("DROP TABLE obs_a.obs_t;", "SELECT who FROM obs_t;")]
    [InlineData("DROP VIEW obs_a.obs_v;", "SELECT who FROM obs_v;")]
    [InlineData("DROP SYNONYM obs_a.obs_s;", "SELECT who FROM obs_s;")]
    [InlineData("DROP FUNCTION obs_a.obs_f;", "SELECT who FROM obs_f();")]
    [InlineData("ALTER SCHEMA obs_b TRANSFER obs_a.obs_only_a;", "SELECT who FROM obs_only_a;")]
    [InlineData("EXEC sp_rename 'obs_a.obs_v', 'obs_gone';", "SELECT who FROM obs_v;")]
    public async Task A_name_a_body_takes_away_is_read_from_dbo_afterwards(string take, string read) =>
        Assert.Equal(
            "who: a | who: dbo",
            (await Run(
                [.. Everywhere, "CREATE TABLE obs_a.obs_only_a (who varchar(5) NOT NULL); INSERT INTO obs_a.obs_only_a VALUES ('a'); CREATE TABLE dbo.obs_only_a (who varchar(5) NOT NULL); INSERT INTO dbo.obs_only_a VALUES ('dbo');", $"CREATE PROCEDURE obs_a.obs_take AS {take}", $"CREATE PROCEDURE obs_a.obs_p AS {read}"],
                "EXEC obs_a.obs_p; EXEC obs_a.obs_take; EXEC obs_a.obs_p;")).ToString());

    [Theory]
    [InlineData("CREATE SYNONYM obs_a.obs_no_a FOR obs_a.obs_t;", "a")]
    [InlineData("ALTER SCHEMA obs_a TRANSFER obs_b.obs_no_a;", "b")]
    [InlineData("EXEC sp_rename 'obs_a.obs_t', 'obs_no_a';", "a")]
    [InlineData("CREATE TABLE obs_a.obs_no_a (who varchar(5) NULL); INSERT INTO obs_a.obs_no_a VALUES ('made');", "made")]
    // obs_no_a is in dbo and obs_b, never obs_a, until the body puts one there.
    public async Task A_name_a_body_makes_is_read_in_place_of_dbos(string make, string made) =>
        Assert.Equal(
            $"who: dbo | who: {made}",
            (await Run(
                [.. Everywhere, $"CREATE PROCEDURE obs_a.obs_make AS {make}", "CREATE PROCEDURE obs_a.obs_p AS SELECT who FROM obs_no_a;"],
                "EXEC obs_a.obs_p; EXEC obs_a.obs_make; EXEC obs_a.obs_p;")).ToString());

    /// <summary>
    /// The statement runs only where <c>obs_a.obs_lacked</c> is there, and then the name means it. Without the table each is refused, but for a <c>DROP</c> with
    /// <c>IF EXISTS</c>, after which the name is <c>dbo</c>'s.
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE obs_a.obs_lacked ADD note int NULL;", "4902")]
    [InlineData("CREATE INDEX obs_ix ON obs_a.obs_lacked (who);", "1088")]
    [InlineData("CREATE TABLE dbo.obs_refers (who varchar(5) NOT NULL REFERENCES obs_a.obs_lacked (who));", "1767")]
    [InlineData("EXEC ('CREATE TRIGGER obs_a.obs_quiet ON obs_a.obs_lacked AFTER INSERT AS RETURN');", "8197")]
    [InlineData("EXEC ('CREATE VIEW dbo.obs_reads AS SELECT who FROM obs_a.obs_lacked');", "208")]
    [InlineData("EXEC ('CREATE FUNCTION dbo.obs_reads() RETURNS table AS RETURN SELECT who FROM obs_a.obs_lacked');", "208")]
    [InlineData("DROP TABLE IF EXISTS obs_a.obs_lacked;", null)]
    public async Task A_name_without_a_schema_is_the_table_that_another_statement_needs(string statement, string? refused)
    {
        string[] both = [.. Everywhere, "CREATE TABLE dbo.obs_lacked (who varchar(5) NOT NULL); INSERT INTO dbo.obs_lacked VALUES ('dbo');", "CREATE PROCEDURE obs_a.obs_p AS SELECT who FROM obs_lacked;"];
        const string There = "CREATE TABLE obs_a.obs_lacked (who varchar(5) NOT NULL PRIMARY KEY); INSERT INTO obs_a.obs_lacked VALUES ('a');";

        Assert.Equal(refused is null ? "who: dbo" : "who: a", (await Run([.. both, There, statement], "EXEC obs_a.obs_p;")).ToString());
        var without = (await Run(both, statement + " EXEC obs_a.obs_p;")).ToString();
        if (refused is null)
            Assert.Equal("who: dbo", without);
        else
            Assert.Contains(refused, without, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "CREATE SYNONYM obs_new FOR obs_a.obs_t;", "obs_new", "dbo: s: dbo // obs_other: s: obs_b")]
    [InlineData("", "CREATE TABLE obs_new (who int NULL);", "obs_new", "dbo: s: dbo // obs_other: s: obs_b")]
    [InlineData("WITH EXECUTE AS 'obs_other'", "CREATE SYNONYM obs_new FOR obs_a.obs_t;", "obs_new", "dbo: s: obs_b // obs_other: s: obs_b")]
    [InlineData("", "DROP VIEW obs_v;", "obs_v", "dbo: s: obs_a,obs_b // obs_other: s: dbo,obs_a")]
    [InlineData("", "EXEC sp_rename 'obs_v', 'obs_gone';", "obs_v", "dbo: s: obs_a,obs_b // obs_other: s: dbo,obs_a")]
    [InlineData("", "DROP TABLE obs_d;", "obs_d", "dbo: s: - // obs_other: s: -")]
    // Never the procedure's schema, obs_a: the executing user's default schema, and for a drop or a rename dbo where that schema
    // has none of the name. obs_v is in all three schemas, and obs_d in dbo alone.
    public async Task A_name_a_body_makes_or_drops_without_a_schema_is_the_callers(string options, string body, string name, string expected) =>
        Assert.Equal(
            expected,
            await AsBoth(
                [.. EverywhereOwned, "CREATE TABLE dbo.obs_d (n int NULL);", $"CREATE PROCEDURE obs_a.obs_do {options} AS {body}"],
                $"EXEC obs_a.obs_do; SELECT ISNULL(STRING_AGG(SCHEMA_NAME(schema_id), ',') WITHIN GROUP (ORDER BY SCHEMA_NAME(schema_id)), '-') AS s FROM sys.objects WHERE name = '{name}';"));

    /// <summary>
    /// A statement that is neither a query nor a write, in a procedure of <c>obs_a</c>, of a table that all three schemas have: <c>changed</c> says which one it
    /// was. Each table has two rows, the second added after its statistics were made.
    /// </summary>
    [Theory]
    [InlineData("TRUNCATE TABLE obs_m;", "EXISTS (SELECT 1 FROM sys.partitions AS p WHERE p.object_id = t.object_id AND p.rows = 0)")]
    [InlineData("ALTER TABLE obs_m ADD extra int NULL;", "COL_LENGTH(SCHEMA_NAME(t.schema_id) + '.obs_m', 'extra') IS NOT NULL")]
    [InlineData("CREATE INDEX obs_ix ON obs_m (who);", "EXISTS (SELECT 1 FROM sys.indexes AS i WHERE i.object_id = t.object_id AND i.name = 'obs_ix')")]
    [InlineData("GRANT SELECT ON obs_m TO public;", "EXISTS (SELECT 1 FROM sys.database_permissions AS p WHERE p.class = 1 AND p.major_id = t.object_id)")]
    [InlineData("UPDATE STATISTICS obs_m;", "EXISTS (SELECT 1 FROM sys.stats AS s CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS p WHERE s.object_id = t.object_id AND p.rows = 2)")]
    [InlineData("DBCC CHECKIDENT ('obs_m', RESEED, 50) WITH NO_INFOMSGS;", "IDENT_CURRENT(SCHEMA_NAME(t.schema_id) + '.obs_m') = 50")]
    [InlineData("DISABLE TRIGGER obs_quiet ON obs_m;", "EXISTS (SELECT 1 FROM sys.triggers AS r WHERE r.parent_id = t.object_id AND r.is_disabled = 1)")]
    public async Task A_table_another_statement_of_a_body_names_without_a_schema_is_the_callers(string statement, string changed)
    {
        static string Table(string schema) =>
            $"CREATE TABLE {schema}.obs_m (n int IDENTITY NOT NULL, who int NOT NULL); INSERT INTO {schema}.obs_m VALUES (1); CREATE STATISTICS obs_st ON {schema}.obs_m (who); INSERT INTO {schema}.obs_m VALUES (2);";
        static string Trigger(string schema) => $"CREATE TRIGGER {schema}.obs_quiet ON {schema}.obs_m AFTER INSERT AS RETURN;";

        Assert.Equal(
            "dbo: s: dbo // obs_other: s: obs_b",
            await AsBoth(
                [.. EverywhereOwned, Table("dbo"), Table("obs_a"), Table("obs_b"), Trigger("dbo"), Trigger("obs_a"), Trigger("obs_b"), $"CREATE PROCEDURE obs_a.obs_do AS {statement}"],
                $"EXEC obs_a.obs_do; SELECT ISNULL(STRING_AGG(SCHEMA_NAME(t.schema_id), ',') WITHIN GROUP (ORDER BY SCHEMA_NAME(t.schema_id)), '-') AS s FROM sys.tables AS t WHERE t.name = 'obs_m' AND {changed};"));
    }

    /// <summary>
    /// A procedure that makes a temporary table which its caller has too, and what it then reads by the name: its own, or the caller's where its own was dropped by a
    /// database's trigger or was never made. A cursor whose table was dropped before it was opened reads neither.
    /// </summary>
    [Theory]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); UPDATE STATISTICS #obs_n; SELECT who FROM #obs_n;", "who: body")]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); UPDATE STATISTICS dbo.obs_counted; SELECT who FROM #obs_n;", "who: caller")]
    [InlineData("SET NOEXEC ON; CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); SET NOEXEC OFF; SELECT who FROM #obs_n;", "who: caller")]
    [InlineData("SET FMTONLY ON; CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); SET FMTONLY OFF; SELECT who FROM #obs_n;", "who: caller")]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); DECLARE @who varchar(10); DECLARE c CURSOR LOCAL FOR SELECT who FROM #obs_n; OPEN c; FETCH NEXT FROM c INTO @who; SELECT @who AS who;", "who: body")]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); DECLARE @who varchar(10); DECLARE c CURSOR LOCAL FOR SELECT who FROM #obs_n; DROP TABLE #obs_n; OPEN c; FETCH NEXT FROM c INTO @who; SELECT @who AS who;", " ! 16943")]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); DECLARE @who varchar(10); DECLARE c CURSOR LOCAL STATIC FOR SELECT who FROM #obs_n; DROP TABLE #obs_n; OPEN c; FETCH NEXT FROM c INTO @who; SELECT @who AS who;", " ! 16943")]
    [InlineData("CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('body'); DECLARE @who varchar(10); DECLARE @c CURSOR; SET @c = CURSOR FOR SELECT who FROM #obs_n; DROP TABLE #obs_n; OPEN @c; FETCH NEXT FROM @c INTO @who; SELECT @who AS who;", " ! 16943")]
    public async Task A_body_that_makes_a_temporary_table_may_still_read_its_callers(string body, string expected) =>
        Assert.Equal(expected, (await Run(
            [
                "CREATE TABLE dbo.obs_counted (n int NOT NULL);",
                "CREATE TRIGGER obs_statistics ON DATABASE FOR UPDATE_STATISTICS AS IF OBJECT_ID('tempdb..#obs_n') IS NOT NULL DROP TABLE #obs_n;",
                $"CREATE PROCEDURE dbo.obs_do AS {body}",
            ],
            "SET NOCOUNT ON; CREATE TABLE #obs_n (who varchar(10)); INSERT INTO #obs_n VALUES ('caller'); EXEC dbo.obs_do;")).ToString());

    [Fact]
    public async Task A_write_through_a_join_changes_the_table_variable_whose_column_it_sets() =>
        Assert.Equal("variable,kept: 9,1", (await Run(
            ["CREATE TABLE dbo.obs_hive (id int NOT NULL, n int NOT NULL); INSERT INTO dbo.obs_hive VALUES (1, 1);"],
            """
            SET NOCOUNT ON; DECLARE @t TABLE (id int NOT NULL, n int NOT NULL); INSERT INTO @t VALUES (1, 1);
            UPDATE d SET n = 9 FROM (SELECT t.n FROM @t AS t JOIN dbo.obs_hive AS h ON h.id = t.id) AS d;
            SELECT (SELECT t.n FROM @t AS t) AS variable, (SELECT h.n FROM dbo.obs_hive AS h) AS kept;
            """)).ToString());

    /// <summary>Each form takes every column of <c>obs_wide</c>, so a column added to it changes what the form gives or whether it is accepted.</summary>
    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_wide AS w JOIN dbo.obs_same AS s ON s.id = w.id WHERE EXISTS (SELECT w.* EXCEPT SELECT s.*);")]
    [InlineData("SELECT x.* FROM dbo.obs_wide AS w CROSS APPLY (SELECT w.*) AS x;")]
    [InlineData("DELETE s OUTPUT w.* FROM dbo.obs_same AS s JOIN dbo.obs_wide AS w ON w.id = s.id;")]
    [InlineData("SELECT CHECKSUM(*) AS n FROM dbo.obs_wide;")]
    [InlineData("SELECT BINARY_CHECKSUM(*) AS n FROM dbo.obs_wide;")]
    [InlineData("DELETE s OUTPUT dbo.obs_wide.* FROM dbo.obs_same AS s JOIN dbo.obs_wide ON obs_wide.id = s.id;")]
    [InlineData("MERGE dbo.obs_wide AS t USING dbo.obs_same AS s ON t.id = s.id WHEN MATCHED AND EXISTS (SELECT t.* EXCEPT SELECT s.*) THEN DELETE; SELECT @@ROWCOUNT AS n;")]
    [InlineData("UPDATE dbo.obs_wide SET id = CHECKSUM(*) + 5; SELECT w.id FROM dbo.obs_wide AS w;")]
    [InlineData("DELETE FROM dbo.obs_wide WHERE CHECKSUM(*) = 1; SELECT @@ROWCOUNT AS n;")]
    [InlineData("UPDATE dbo.obs_wide SET id = 2 WHERE EXISTS (SELECT obs_wide.* EXCEPT SELECT s.* FROM dbo.obs_same AS s); SELECT @@ROWCOUNT AS n;")]
    [InlineData("UPDATE dbo.obs_wide SET id = 2 FROM dbo.obs_same AS s WHERE s.id = obs_wide.id AND EXISTS (SELECT obs_wide.* EXCEPT SELECT s.*); SELECT @@ROWCOUNT AS n;")]
    public async Task A_star_of_an_outer_source_of_a_write_or_in_a_checksum_takes_every_column(string sql)
    {
        string[] setup = ["CREATE TABLE dbo.obs_wide (id int NOT NULL); INSERT INTO dbo.obs_wide VALUES (1);", "CREATE TABLE dbo.obs_same (id int NOT NULL); INSERT INTO dbo.obs_same VALUES (1);"];
        var before = await Run(setup, sql);
        var after = await Run([.. setup, "ALTER TABLE dbo.obs_wide ADD extra int NOT NULL DEFAULT 7;"], sql);

        Assert.Null(before.Error);
        Assert.NotEqual(before.ToString(), after.ToString());
    }

    [Fact]
    // An object of any kind takes the name in its schema: a procedure obs_a.obs_no_a hides dbo's table of that name, and a
    // query can't read a procedure.
    public async Task A_procedure_takes_its_name_in_its_schema_from_a_table_of_dbo() =>
        Assert.Equal(
            " ! 208",
            (await Run(
                [.. Everywhere, "CREATE PROCEDURE obs_a.obs_no_a AS SELECT 1 AS n;", "CREATE PROCEDURE obs_a.obs_p AS SELECT who FROM obs_no_a;"],
                "EXEC obs_a.obs_p;")).ToString());

    [Fact]
    // A type is the exception within a body, whose DECLARE was compiled before the DROP ran; another module's next call reads
    // the type afresh. Run in a database of the test's own, as a type created in the transaction that uses it deadlocks.
    public async Task A_type_a_body_makes_or_drops_changes_what_another_modules_variable_is()
    {
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        string[] setup =
        [
            "CREATE SCHEMA obs_a;",
            "CREATE TYPE dbo.obs_ty FROM bigint; CREATE TYPE obs_a.obs_ty FROM int;",
            "CREATE PROCEDURE obs_a.obs_p AS BEGIN DECLARE @v obs_ty = 3; SELECT CAST(SQL_VARIANT_PROPERTY(@v, 'BaseType') AS sysname) AS t; END;",
            "CREATE PROCEDURE obs_a.obs_drop AS DROP TYPE obs_a.obs_ty;",
        ];
        foreach (var batch in setup)
            await database.ExecuteAsync(batch, token);

        Assert.Equal("t: int | t: bigint", (await Committed(database, "EXEC obs_a.obs_p; EXEC obs_a.obs_drop; EXEC obs_a.obs_p;", token)).ToString());
    }

    [Fact]
    public async Task Columns_a_body_renames_swap_what_a_name_reads() =>
        Assert.Equal(
            "t: varchar | t: int",
            (await Run(
                [
                    .. TwoSchemas,
                    "CREATE TABLE obs_a.obs_c (x varchar(5) NOT NULL, y int NOT NULL); INSERT INTO obs_a.obs_c VALUES ('v', 1);",
                    "CREATE PROCEDURE obs_a.obs_p AS SELECT CAST(SQL_VARIANT_PROPERTY(x, 'BaseType') AS sysname) AS t FROM obs_a.obs_c;",
                    "CREATE PROCEDURE obs_a.obs_swap AS BEGIN EXEC sp_rename 'obs_a.obs_c.x', 'z', 'COLUMN'; EXEC sp_rename 'obs_a.obs_c.y', 'x', 'COLUMN'; EXEC sp_rename 'obs_a.obs_c.z', 'y', 'COLUMN'; END;",
                ],
                "EXEC obs_a.obs_p; EXEC obs_a.obs_swap; EXEC obs_a.obs_p;")).ToString());

    [Fact]
    // An EXEC without a schema follows the caller, so a procedure renamed into the caller's default schema is the one run.
    public async Task A_procedure_a_body_renames_into_the_callers_schema_is_the_one_run() =>
        Assert.Equal(
            "dbo: who: dbo | who: dbo // obs_other: who: dbo | who: b",
            await AsBoth(
                [
                    .. EverywhereOwned,
                    "CREATE PROCEDURE dbo.obs_q AS SELECT 'dbo' AS who;",
                    "CREATE PROCEDURE obs_b.obs_r AS SELECT 'b' AS who;",
                    "CREATE PROCEDURE obs_a.obs_ren AS EXEC sp_rename 'obs_b.obs_r', 'obs_q';",
                    "CREATE PROCEDURE obs_a.obs_p AS EXEC obs_q;",
                ],
                "EXEC obs_a.obs_p; EXEC obs_a.obs_ren; EXEC obs_a.obs_p;"));

    [Fact]
    public async Task Sp_addtype_makes_a_type_of_dbos_and_takes_its_name_whole() =>
        Assert.Equal(
            "dbo: s,name: dbo,obs_Crate | s,name: dbo,obs_a.obs_e // obs_other: s,name: dbo,obs_Crate | s,name: dbo,obs_a.obs_e",
            await AsBoth(
                [.. EverywhereOwned, "CREATE PROCEDURE obs_a.obs_p AS BEGIN EXEC sp_addtype 'obs_Crate', 'nvarchar(40)'; EXEC sp_addtype @phystype = 'int', @typename = 'obs_a.obs_e'; END;"],
                "EXEC obs_a.obs_p; SELECT SCHEMA_NAME(schema_id) AS s, name FROM sys.types WHERE name = 'obs_Crate'; SELECT SCHEMA_NAME(schema_id) AS s, name FROM sys.types WHERE name = 'obs_a.obs_e';"));
}
