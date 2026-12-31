namespace Haruspex.Tests.Inference;

// A module's own error is given only where the views and functions it reads are there, as only where its tables are. Over one the server refuses, a
// procedure is created and fails when it runs, so HAR2109 says nothing of it (observed: RefusedQueryObservationTests, over the same forms).
public partial class RefusedObjectTests
{
    /// <summary>The forms the project's scripts are read with; the rest stop the run, being no T-SQL.</summary>
    public static TheoryData<string> ModuleFormsRead() => [.. ModuleForms.All.Where(f => !f.IsUnread).Select(f => f.Sql)];

    [Theory]
    [MemberData(nameof(ModuleFormsRead))]
    public void A_procedure_is_warned_of_only_where_the_server_surely_creates_the_view_or_function_it_reads(string sql) => AssertWarnedOnlyOverACreatedModule(sql, "Latin1_General_100_CI_AS");

    // Which collation the database has makes no difference to one whose strings all have it (observed: Views_over_strings_of_the_database_s_collation_are_created_whatever_it_is).
    [Theory]
    [MemberData(nameof(ModuleFormsRead))]
    public void So_it_is_where_nothing_names_the_database_s_collation(string sql) => AssertWarnedOnlyOverACreatedModule(sql, null);

    // Where it meets a column whose COLLATE names one, whether the two differ depends on the database's.
    [Theory]
    [InlineData("SELECT t.s AS k FROM dbo.t AS t WHERE t.s = t.s", true)]
    [InlineData("SELECT t.s AS k FROM dbo.t AS t UNION SELECT m.b FROM dbo.mix AS m", true)]
    [InlineData("SELECT t.s, c.a FROM dbo.t AS t CROSS JOIN dbo.co AS c", true)]
    [InlineData("SELECT t.s AS k FROM dbo.t AS t JOIN dbo.co AS c ON c.a = t.s", false)]
    [InlineData("SELECT t.s AS k FROM dbo.t AS t EXCEPT SELECT c.a FROM dbo.co AS c", false)]
    public void Where_nothing_names_it_a_view_is_there_only_if_the_strings_that_meet_have_it(string query, bool warned)
    {
        var definitions = string.Join("\nGO\n", [.. ModuleForms.Before, $"CREATE VIEW dbo.v AS {query}"]);
        var (outcome, reader) = InKind("procedure", "", "SELECT 5 AS z FROM dbo.v AS q CROSS JOIN (SELECT 1) AS d", null, 170, definitions);

        Assert.Equal(warned, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
    }

    private static void AssertWarnedOnlyOverACreatedModule(string sql, string? collation)
    {
        var form = ModuleForms.All.Single(f => f.Sql == sql);
        Assert.False(form is { IsSure: true, Refused: not null });
        var query = form.Reader["CREATE PROCEDURE dbo.p AS ".Length..];

        var (outcome, reader) = InKind("procedure", "", query, collation, 170, string.Join("\nGO\n", [.. ModuleForms.Before, sql]));

        Assert.Equal(form.IsSure, Refusals(outcome).Any(w => w.Message.StartsWith(reader + ": ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT k FROM dbo.a;", true)]
    [InlineData("CREATE SCHEMA own;\nGO\nCREATE VIEW own.v AS SELECT k FROM dbo.a;", true)]
    [InlineData("CREATE VIEW own.v AS SELECT k FROM dbo.a;", false)]
    // Taken by a type of its own set of names, an object that shares the view's, or a constraint.
    [InlineData("CREATE TYPE dbo.v FROM int;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;", true)]
    [InlineData("CREATE SEQUENCE dbo.v;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;", false)]
    [InlineData("CREATE SEQUENCE dbo.v;\nGO\nCREATE FUNCTION dbo.v() RETURNS TABLE AS RETURN SELECT k FROM dbo.a;", false)]
    [InlineData("CREATE TABLE dbo.b (k int CONSTRAINT v CHECK (k > 0));\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;", false)]
    // What stands around it in its script (observed: A_view_or_function_is_not_there_where_its_script_may_not_leave_it).
    [InlineData("BEGIN TRANSACTION;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;\nGO\nROLLBACK;", false)]
    [InlineData("SET NOEXEC ON;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;\nGO\nSET NOEXEC OFF;", false)]
    [InlineData("CREATE VIEW dbo.v AS SELECT k FROM dbo.a;\nGO\nEXEC sp_rename 'dbo.v', 'w';", false)]
    [InlineData("CREATE VIEW dbo.v AS SELECT k FROM dbo.a;\nGO\nALTER VIEW dbo.v AS SELECT k AS j FROM dbo.a;", false)]
    [InlineData("CREATE VIEW dbo.v AS SELECT k FROM dbo.a;\nGO\nCREATE OR ALTER VIEW dbo.v AS SELECT k AS j FROM dbo.a;", true)]
    [InlineData("DROP VIEW IF EXISTS dbo.v;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;", true)]
    [InlineData("SET ANSI_NULLS ON;\nGO\nSET QUOTED_IDENTIFIER ON;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.a;", true)]
    [InlineData("BEGIN TRANSACTION;\nGO\nCREATE FUNCTION dbo.v() RETURNS TABLE AS RETURN SELECT k FROM dbo.a;\nGO\nROLLBACK;", false)]
    // What it reads.
    [InlineData("CREATE TABLE dbo.b (k int PRIMARY KEY, j int PRIMARY KEY);\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.b;", false)]
    [InlineData("CREATE VIEW dbo.w AS SELECT ABS(k, 1) AS k FROM dbo.a;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.w;", false)]
    [InlineData("CREATE VIEW dbo.w AS SELECT k FROM dbo.a;\nGO\nCREATE VIEW dbo.v AS SELECT k FROM dbo.w;", true)]
    [InlineData("CREATE VIEW dbo.w AS SELECT k FROM dbo.a;\nGO\nCREATE VIEW dbo.v WITH SCHEMABINDING AS SELECT k FROM dbo.w;", false)]
    [InlineData("CREATE VIEW dbo.w WITH SCHEMABINDING AS SELECT k FROM dbo.a;\nGO\nCREATE VIEW dbo.v WITH SCHEMABINDING AS SELECT k FROM dbo.w;", true)]
    [InlineData("CREATE VIEW dbo.v AS SELECT k FROM a;", true)]
    [InlineData("CREATE VIEW dbo.v WITH SCHEMABINDING AS SELECT k FROM a;", false)]
    [InlineData("CREATE VIEW dbo.v AS SELECT CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN CASE WHEN 1 = 1 THEN 1 END END END END END END END END END END END AS k;", false)]
    public void A_procedure_is_warned_of_only_where_what_its_view_rests_on_is_there(string definitions, bool warned)
    {
        var name = (definitions.Contains(" own.v", StringComparison.Ordinal) ? "own.v" : "dbo.v") + (definitions.Contains("FUNCTION", StringComparison.Ordinal) ? "()" : "");

        Assert.Equal(warned, IsWarned($"CREATE TABLE dbo.a (k int NOT NULL);\nGO\n{definitions}", name));
    }

    // A name of the view's own that the server takes only in brackets is a doubt, in brackets too: what reads a package has no text to tell by.
    [Theory]
    [InlineData("dbo.[v \u00E9]", true)]
    [InlineData("dbo.[v\U0001D49C]", false)]
    [InlineData("[s\U0001D49C].v", false)]
    public void A_procedure_over_a_view_whose_own_name_or_schema_is_in_doubt_is_not_warned_of(string name, bool warned)
    {
        var schema = name.StartsWith("dbo", StringComparison.Ordinal) ? "" : $"CREATE SCHEMA {name[..^2]};\nGO\n";

        Assert.Equal(warned, IsWarned($"CREATE TABLE dbo.a (k int NOT NULL);\nGO\n{schema}CREATE VIEW {name} AS SELECT k FROM dbo.a;", name));
    }

    // The server refuses the call for its name (102), whatever its arguments (observed: A_built_in_functions_name_in_brackets_or_quotes_is_refused).
    [Theory]
    [InlineData("LEN(CAST('<a/>' AS xml))", 8116)]
    [InlineData("[LEN](CAST('<a/>' AS xml))", 102)]
    [InlineData("\"LEN\"(CAST('<a/>' AS xml))", 102)]
    public void The_arguments_of_a_call_by_a_name_in_brackets_or_quotes_are_not_checked(string call, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind("procedure", "", $"SELECT {call} AS z", "Latin1_General_100_CI_AS", 170, "").Outcome)).Message, StringComparison.Ordinal);

    // At 170 regexp_like is a keyword, and a script without brackets around it isn't run (observed: A_name_that_is_a_keyword_at_170_is_none_without_brackets).
    [Theory]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS regexp_like;", false)]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS [regexp_like];", true)]
    [InlineData("CREATE VIEW dbo.v AS SELECT 1 AS k FROM (SELECT 1 AS a) AS Regexp_Like;", false)]
    [InlineData("CREATE VIEW dbo.v AS WITH regexp_like AS (SELECT 1 AS a) SELECT 1 AS k;", false)]
    [InlineData("CREATE VIEW dbo.v (regexp_like) AS SELECT 1 AS k;", false)]
    [InlineData("CREATE TABLE dbo.v (regexp_like int);", false)]
    [InlineData("CREATE TABLE dbo.v (a int CONSTRAINT regexp_like CHECK (a > 1));", false)]
    [InlineData("CREATE TABLE dbo.regexp_like (a int);\nGO\nCREATE VIEW dbo.v AS SELECT a FROM dbo.[regexp_like];", false)]
    public void A_name_that_is_a_keyword_at_170_leaves_what_has_it_in_doubt(string definitions, bool warned) =>
        Assert.Equal(warned, IsWarned(definitions, "dbo.v"));

    [Theory]
    [InlineData(32, false, true)]
    [InlineData(33, false, false)]
    [InlineData(32, true, true)]
    [InlineData(33, true, false)]
    public void A_procedure_is_warned_of_only_over_views_that_are_not_too_deep_in_each_other(int depth, bool withFunctions, bool warned)
    {
        var (definitions, last) = ModuleForms.Chain(depth, withFunctions);

        Assert.Equal(warned, IsWarned(string.Join("\nGO\n", definitions), last));
        Assert.Equal(warned, IsWarned(string.Join("\nGO\n", [.. definitions, "CREATE VIEW dbo.short AS SELECT k FROM dbo.a"]), $"{last} AS deep CROSS JOIN dbo.short"));
    }
}
