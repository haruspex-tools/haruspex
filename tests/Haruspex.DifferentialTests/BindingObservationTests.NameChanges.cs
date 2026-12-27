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
}
