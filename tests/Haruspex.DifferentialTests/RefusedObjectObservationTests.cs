using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses at CREATE, with the error it gives, at compatibility 160 and 170, and what creates each one instead: the
/// errors and remedies of HAR2109 (RefusedObjectTests). A view's errors are not a derived table's: a column without a name is 4511
/// in a view and 4514 in an inline function, where a derived table gives 8155.
/// </summary>
public partial class RefusedObjectObservationTests(SqlServerFixture server) : NewDatabaseObservations(server)
{
    private const string Item = "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL); INSERT INTO dbo.item VALUES (7, N'seven', 9);";
    private const string RepeatedWith = "WITH a AS (SELECT id FROM dbo.item), a AS (SELECT qty FROM dbo.item) SELECT * FROM a";

    [Theory]
    [InlineData(160, "CREATE VIEW dbo.v AS " + RepeatedWith + ";", 239)]
    [InlineData(170, "CREATE VIEW dbo.v AS " + RepeatedWith + ";", 239)]
    [InlineData(160, "CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id, ID FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id AS x, qty AS x FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id, id FROM dbo.item UNION ALL SELECT 1, 2;", 4506)]
    [InlineData(160, "CREATE VIEW dbo.v (x, x) AS SELECT id, qty FROM dbo.item;", 8156)]
    [InlineData(170, "CREATE VIEW dbo.v (x, x) AS SELECT id, qty FROM dbo.item;", 8156)]
    [InlineData(160, "CREATE VIEW dbo.v AS SELECT id, qty + 1 FROM dbo.item;", 4511)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id, qty + 1 FROM dbo.item;", 4511)]
    [InlineData(160, "CREATE VIEW dbo.v (a) AS SELECT id, qty FROM dbo.item;", 8158)]
    [InlineData(170, "CREATE VIEW dbo.v (a) AS SELECT id, qty FROM dbo.item;", 8158)]
    [InlineData(160, "CREATE VIEW dbo.v (a, b, c) AS SELECT id, qty FROM dbo.item;", 8159)]
    [InlineData(170, "CREATE VIEW dbo.v (a, b, c) AS SELECT id, qty FROM dbo.item;", 8159)]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN " + RepeatedWith + ";", 239)]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN " + RepeatedWith + ";", 239)]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, id FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT 1 AS a, 2 AS A;", 4506)]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id;", 4506)]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, qty + 1 FROM dbo.item;", 4514)]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id, qty + 1 FROM dbo.item;", 4514)]
    [InlineData(170, "CREATE VIEW dbo.v (a, b) AS SELECT id FROM dbo.item;", 8159)]
    [InlineData(170, "CREATE VIEW dbo.v AS SELECT id AS x, qty AS [x ] FROM dbo.item;", 4506)]
    [InlineData(170, "CREATE VIEW dbo.v ([ x], [ x  ]) AS SELECT id, qty FROM dbo.item;", 8156)]
    public async Task Each_view_or_inline_function_is_refused_with_its_error(int level, string definition, int error) => Assert.Equal($"! {error}", await OnCollation("Latin1_General_100_CI_AS", definition, AtLevel(level), Item));

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v, v FROM a;", 239)]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id, qty + 1 FROM dbo.item;", 4506)]
    [InlineData("CREATE VIEW dbo.v AS SELECT qty + 1, id, id FROM dbo.item;", 4506)]
    [InlineData("CREATE VIEW dbo.v (x, x, y) AS SELECT id, qty FROM dbo.item;", 8159)]
    [InlineData("CREATE VIEW dbo.v (x) AS SELECT id, qty + 1 FROM dbo.item;", 8158)]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v, v FROM a;", 239)]
    public async Task Where_several_refusals_apply_the_server_reports_one_first(string definition, int error) => Assert.Equal($"! {error}", await OnCollation("Latin1_General_100_CI_AS", definition, AtLevel(await Server.TopLevelAsync()), Item));

    [Theory]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS WITH a AS (SELECT id FROM dbo.item), b AS (SELECT qty FROM dbo.item) SELECT * FROM b;", "9")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS WITH a AS (SELECT id FROM dbo.item), b AS (SELECT qty FROM dbo.item) SELECT * FROM b;", "9")]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS SELECT id, id AS id2 FROM dbo.item;", "7,7")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS SELECT id, id AS id2 FROM dbo.item;", "7,7")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r (x, y) AS SELECT id, id FROM dbo.item;", "7,7")]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS SELECT id, qty + 1 AS q1 FROM dbo.item;", "7,10")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS SELECT id, qty + 1 AS q1 FROM dbo.item;", "7,10")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r (i, q) AS SELECT id, qty + 1 FROM dbo.item;", "7,10")]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r (a, b) AS SELECT id, qty FROM dbo.item;", "7,9")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r (a, b) AS SELECT id, qty FROM dbo.item;", "7,9")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE VIEW dbo.r AS SELECT id, qty FROM dbo.item UNION ALL SELECT 1, 2;", "7,9;1,2")]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.r() RETURNS TABLE AS RETURN SELECT id, id AS id2 FROM dbo.item;", "7,7")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.r() RETURNS TABLE AS RETURN SELECT id, id AS id2 FROM dbo.item;", "7,7")]
    [InlineData(160, "Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.r() RETURNS TABLE AS RETURN SELECT id, qty + 1 AS q1 FROM dbo.item;", "7,10")]
    [InlineData(170, "Latin1_General_100_CI_AS", "CREATE FUNCTION dbo.r() RETURNS TABLE AS RETURN SELECT id, qty + 1 AS q1 FROM dbo.item;", "7,10")]
    [InlineData(170, "Latin1_General_100_CS_AS", "CREATE VIEW dbo.r AS SELECT id AS x, qty AS X FROM dbo.item;", "7,9")]
    [InlineData(170, "Latin1_General_100_BIN2", "CREATE FUNCTION dbo.r() RETURNS TABLE AS RETURN SELECT 1 AS a, 2 AS A;", "1,2")]
    public async Task Each_remedy_is_created(int level, string collation, string definition, string rows)
    {
        // The remedy each warning gives: a CTE renamed, a column renamed with AS or named by the column list, or a list of the right length.
        var read = definition.Contains("FUNCTION", StringComparison.Ordinal) ? "SELECT * FROM dbo.r();" : "SELECT * FROM dbo.r;";
        Assert.Equal(rows, await OnCollation(collation, read, AtLevel(level), Item, definition));
    }

    [Theory]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN {0} INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN {0} INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN INSERT @t VALUES (1); RETURN; {0} INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; {0} SELECT @x = id FROM a; RETURN @x; END;")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; {0} SELECT @x = id FROM a; RETURN @x; END;")]
    [InlineData(160, "CREATE PROCEDURE dbo.q AS {0} SELECT id FROM a;")]
    [InlineData(170, "CREATE PROCEDURE dbo.q AS {0} SELECT id FROM a;")]
    [InlineData(170, "CREATE PROCEDURE dbo.q AS SELECT 1 AS one; RETURN; {0} SELECT id FROM a;")]
    [InlineData(160, "CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS BEGIN {0} SELECT id FROM a; END;")]
    [InlineData(170, "CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS BEGIN {0} SELECT id FROM a; END;")]
    public async Task Each_body_that_names_a_cte_twice_is_refused(int level, string definition)
    {
        // The whole body is compiled at CREATE, so a WITH after a RETURN refuses it too. Renaming one CTE creates it.
        string With(string second) => string.Format(System.Globalization.CultureInfo.InvariantCulture, definition, $"WITH a AS (SELECT id FROM dbo.item), {second} AS (SELECT qty FROM dbo.item)");

        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", With("a"), AtLevel(level), Item));
        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", With("A"), AtLevel(level), Item));
        Assert.Equal("", await OnCollation("Latin1_General_100_CI_AS", With("b"), AtLevel(level), Item));
        Assert.Equal("", await OnCollation("Latin1_General_100_CS_AS", With("A"), AtLevel(level), Item));
    }

    [Theory]
    // A view or inline function resolves every name first, and a missing one is the error, so the remedy for 239 or 4506 doesn't create it.
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT x AS v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 208")]
    [InlineData("CREATE VIEW dbo.v AS SELECT m.a, m.a FROM dbo.nowhere AS m;", "! 208")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id, id, absent FROM dbo.item;", "! 207")]
    [InlineData("CREATE VIEW dbo.v AS WITH a AS (SELECT dbo.vanished() AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 4121")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN WITH a AS (SELECT x AS v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 208")]
    // A procedure, trigger, or multi-statement or scalar function waits to resolve a statement that names what is missing, and
    // checks its CTEs only then: it is created.
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT x FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT * FROM a;", "")]
    [InlineData("CREATE PROCEDURE dbo.q AS CREATE TABLE #t (v int); WITH a AS (SELECT v FROM #t), a AS (SELECT 2 AS v) SELECT v FROM a;", "")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT dbo.vanished() AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT x AS v FROM elsewhere.dbo.t), a AS (SELECT 2 AS v) SELECT v FROM a;", "")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (v int) AS BEGIN WITH a AS (SELECT x AS v FROM dbo.nowhere), a AS (SELECT 2 AS v) INSERT @t SELECT v FROM a; RETURN; END;", "")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; WITH a AS (SELECT x AS v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT @x = v FROM a; RETURN @x; END;", "")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS WITH a AS (SELECT x AS v FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT v FROM a;", "")]
    // A missing column of a table that exists is the error; a missing name elsewhere in the body, or in another statement, is not.
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT absent AS v FROM dbo.item), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 207")]
    [InlineData("CREATE PROCEDURE dbo.q AS WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a CROSS JOIN dbo.nowhere;", "! 239")]
    [InlineData("CREATE PROCEDURE dbo.q AS SELECT * FROM dbo.nowhere; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 239")]
    [InlineData("CREATE PROCEDURE dbo.q AS EXEC dbo.vanished; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 239")]
    [InlineData("CREATE PROCEDURE dbo.q AS DECLARE @t TABLE (v int); WITH a AS (SELECT v FROM @t), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 239")]
    [InlineData("CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS WITH a AS (SELECT id AS v FROM inserted), a AS (SELECT 2 AS v) SELECT v FROM a;", "! 239")]
    public async Task A_module_over_a_missing_object_is_refused_for_that_or_created(string definition, string outcome) =>
        Assert.Equal(outcome, await OnCollation("Latin1_General_100_CI_AS", definition, AtLevel(await Server.TopLevelAsync()), Item));

    [Fact]
    public async Task A_procedure_created_over_a_missing_table_fails_when_it_runs()
    {
        // Created, it fails at EXEC: first for the missing table, and once that exists, for the CTE named twice.
        const string Procedure = "CREATE PROCEDURE dbo.q AS WITH a AS (SELECT x FROM dbo.nowhere), a AS (SELECT 2 AS v) SELECT * FROM a;";

        Assert.Equal("! 208", await OnCollation("Latin1_General_100_CI_AS", "EXEC dbo.q;", Item, Procedure));
        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", "EXEC dbo.q;", Item, Procedure, "CREATE TABLE dbo.nowhere (x int);"));
    }

    [Fact]
    public async Task A_write_to_a_table_whose_trigger_was_refused_fires_no_trigger()
    {
        // The trigger is never created, so the write returns no result set of its own: the only rows are the count's, and the table
        // has no trigger.
        const string Refused = "CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS BEGIN WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT v FROM a; END;";

        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", Refused, Item));
        Assert.Equal(
            "0",
            await OnCollation("Latin1_General_100_CI_AS", $"BEGIN TRY EXEC (N'{Refused}'); END TRY BEGIN CATCH END CATCH; INSERT INTO dbo.item VALUES (8, NULL, 1); SELECT COUNT(*) FROM sys.triggers;", Item));
    }

    [Theory]
    [InlineData("SELECT x AS v FROM dbo.nowhere", "! 208")]
    [InlineData("SELECT x AS v FROM #w", "! 239")]
    public async Task A_write_fires_a_trigger_created_over_a_missing_table_and_fails(string read, string error)
    {
        // Its WITH names a CTE twice, but it reads a table that doesn't exist when it is created, so the server creates it: the write
        // fires it, and fails, for the missing table or, once #w exists, for the CTE; and the row it wrote is rolled back.
        var trigger = $"CREATE TRIGGER dbo.t ON dbo.item AFTER INSERT AS WITH a AS ({read}), a AS (SELECT 2 AS v) SELECT v FROM a;";

        Assert.Equal(error, await OnCollation("Latin1_General_100_CI_AS", "CREATE TABLE #w (x int); INSERT INTO dbo.item VALUES (8, NULL, 1);", Item, trigger));
        Assert.Equal("1", await OnCollation("Latin1_General_100_CI_AS", "BEGIN TRY INSERT INTO dbo.item VALUES (8, NULL, 1); END TRY BEGIN CATCH END CATCH; SELECT COUNT(*) FROM dbo.item;", Item, trigger));
    }
}
