namespace Haruspex.Tests.Inference;

// A table the server would take is there only where its script runs to its CREATE TABLE and leaves what it made (observed:
// RefusedScriptObservationTests, over the same forms).
public partial class RefusedObjectTests
{
    public static TheoryData<string> Scripts() => [.. ScriptForms.All.Select(f => f.ToString())];

    [Theory]
    [MemberData(nameof(Scripts))]
    public void A_procedure_is_warned_of_only_where_its_table_s_script_surely_leaves_the_table(string script)
    {
        var form = ScriptForms.All.Single(f => f.ToString() == script);

        Assert.Equal(form is { IsThere: true, IsDoubted: false }, IsWarned(script, "dbo.t"));
    }

    [Theory]
    [InlineData("CREATE TABLE sales.t (id int NOT NULL);\nGO\nCREATE SCHEMA sales;", false)]
    [InlineData("CREATE SCHEMA sales;\nGO\nCREATE TABLE sales.t (id int NOT NULL);", true)]
    public void A_procedure_is_warned_of_only_where_its_table_s_schema_is_created_before_it(string script, bool warned) =>
        Assert.Equal(warned, IsWarned(script, "sales.t"));

    [Fact]
    public void A_procedure_is_warned_of_only_where_another_script_surely_leaves_its_table_s_schema()
    {
        foreach (var form in ScriptForms.Schemas)
        {
            var (outcome, reader) = InKind("procedure", "", "SELECT 5 AS z FROM zz.t AS q CROSS JOIN (SELECT 1) AS d", "Latin1_General_100_CI_AS", 170, files: [form.ToString(), ScriptForms.TableInSchema]);

            Assert.True(form.IsThere == Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)), form.ToString());
        }
    }

    [Theory]
    [InlineData("PRINT 'nothing';", true)]
    [InlineData("DROP SCHEMA zz;", false)]
    public void A_procedure_is_warned_of_only_where_no_other_script_may_drop_its_table_s_schema(string other, bool warned)
    {
        var (outcome, reader) = InKind("procedure", "", "SELECT 5 AS z FROM zz.t AS q CROSS JOIN (SELECT 1) AS d", "Latin1_General_100_CI_AS", 170, files: ["CREATE SCHEMA zz;", other, ScriptForms.TableInSchema]);

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS a;", true)]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS a;\nGO\nEXEC ('DROP VIEW dbo.v');", false)]
    [InlineData("EXEC ('DROP VIEW IF EXISTS dbo.v');\nGO\nCREATE VIEW dbo.v AS SELECT 1 AS a;", true)]
    public void A_procedure_is_warned_of_only_where_its_view_isn_t_dropped_by_dynamic_sql(string script, bool warned) =>
        Assert.Equal(warned, IsWarned(script, "dbo.v"));

    [Theory]
    [InlineData("USE depot;\nGO\nCREATE TABLE dbo.t (id int);", true)]
    [InlineData("USE master;\nGO\nCREATE DATABASE depot;\nGO\nUSE depot;\nGO\nCREATE TABLE dbo.t (id int);\nGO\nUSE master;", true)]
    [InlineData("CREATE TABLE dbo.u (id int);\nGO\nUSE depot;\nGO\nCREATE TABLE dbo.t (id int);", false)]
    [InlineData("USE depot;\nGO\nCREATE TABLE dbo.u (id int);\nGO\nUSE yard;\nGO\nCREATE TABLE dbo.t (id int);", false)]
    [InlineData("USE tempdb;\nGO\nCREATE TABLE dbo.t (id int);", false)]
    [InlineData("EXECUTE AS USER = 'nobody';\nGO\nCREATE TABLE dbo.t (id int);", false)]
    public void A_procedure_is_warned_of_only_where_one_database_and_user_make_all_of_its_table_s_script(string script, bool warned) =>
        Assert.Equal(warned, IsWarned(script, "dbo.t"));

    [Theory]
    [InlineData(150, true)]
    [InlineData(250, false)]
    public void A_procedure_over_a_table_with_an_expression_too_deep_to_read_is_not_warned_of(int deep, bool warned) =>
        Assert.Equal(warned, IsWarned($"CREATE TABLE dbo.t (a int, b AS {new string('(', deep)}a{new string(')', deep)});", "dbo.t"));

    [Theory]
    // Two batches in two files that need each other, so neither is sure, whichever is asked about first.
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL REFERENCES dbo.c (k)); CREATE TABLE dbo.b (k int NOT NULL PRIMARY KEY);", "CREATE TABLE dbo.c (k int NOT NULL PRIMARY KEY REFERENCES dbo.b (k));", false)]
    [InlineData("CREATE TABLE dbo.t (id int NOT NULL REFERENCES dbo.c (k)); CREATE TABLE dbo.b (k int NOT NULL PRIMARY KEY);", "CREATE TABLE dbo.c (k int NOT NULL PRIMARY KEY);", true)]
    public void A_procedure_is_warned_of_only_where_its_table_s_batch_needs_no_other_that_needs_it(string one, string other, bool warned)
    {
        foreach (var files in new string[][] { [one, other], [other, one] })
        {
            foreach (var read in new[] { "dbo.t", "dbo.b" })
            {
                var (outcome, reader) = InKind("procedure", "", $"SELECT 5 AS z FROM {read} AS q CROSS JOIN (SELECT 1) AS d", "Latin1_General_100_CI_AS", 170, files: files);
                Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
            }
        }
    }

    [Fact]
    public void A_trigger_on_a_table_the_server_refuses_is_refused_for_that_so_not_warned_of()
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, "CREATE TABLE dbo.t (id int PRIMARY KEY, k int PRIMARY KEY);\nGO\nCREATE TRIGGER dbo.r ON dbo.t AFTER INSERT AS SELECT 5 AS z FROM (SELECT 1) AS d;");

        Assert.DoesNotContain(Refusals(outcome), w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.r AS SELECT 5 AS z FROM dbo.t CROSS JOIN (SELECT 1) AS d;\nGO\nCREATE TABLE dbo.t (id int);", false)]
    [InlineData("CREATE TABLE dbo.t (id int);\nGO\nCREATE PROCEDURE dbo.r AS SELECT 5 AS z FROM dbo.t CROSS JOIN (SELECT 1) AS d;", true)]
    public void A_procedure_before_its_table_in_their_script_is_created_so_is_not_warned_of(string script, bool warned)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, script);

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("IF 1 = 0 SET NOEXEC ON;", true)]
    [InlineData("IF 1 = 0 BEGIN PRINT 'no'; SET NOEXEC ON; END;", true)]
    [InlineData("IF 1 = 0 SET NOEXEC ON;\nGO\nSET NOEXEC OFF;", false)]
    [InlineData("SET NOEXEC ON;", false)]
    public void An_install_script_s_guard_stops_its_own_procedures_with_its_tables_and_no_other_file_s(string guard, bool warned)
    {
        var script = guard + "\nGO\nCREATE TABLE dbo.t (id int);\nGO\nCREATE PROCEDURE dbo.r AS SELECT 5 AS z FROM dbo.t CROSS JOIN (SELECT 1) AS d;";
        var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, script);

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal)));
        Assert.False(IsWarned(script, "dbo.t"));
    }

    [Fact]
    public void A_procedure_that_may_be_created_without_its_script_s_table_is_not_warned_of()
    {
        foreach (var (isProcedureAlone, batches) in ScriptForms.Guarded)
        {
            var script = string.Join("\nGO\n", batches).Replace("SELECT id FROM dbo.t", "SELECT 5 AS z FROM dbo.t CROSS JOIN (SELECT 1) AS d", StringComparison.Ordinal);
            var (outcome, _) = InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", 170, script);

            Assert.True(!isProcedureAlone == Refusals(outcome).Any(w => w.Message.StartsWith("dbo.r: ", StringComparison.Ordinal)), script);
        }
    }

    [Theory]
    [InlineData("dbo.th", "u int NULL", true)]
    [InlineData("dbo.t", "u int NULL", false)]
    [InlineData("dbo.th", "u int NULL CONSTRAINT th UNIQUE", false)]
    [InlineData("dbo.th", "u int NULL CONSTRAINT th CHECK (u > 0)", false)]
    public void A_temporal_table_whose_history_takes_a_name_of_its_own_is_not_there(string history, string column, bool warned) =>
        Assert.Equal(warned, IsWarned($"CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, {column}, f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, e datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, e)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = {history}));", "dbo.t"));
}
