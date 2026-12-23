using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A module whose derived table, CTE or VALUES list SQL Server refuses for its columns (8155, 8156, 8158, 8159, 10709), or that
// holds a construct the declared compatibility level refuses at CREATE, never exists: what reads it is unknown, in every kind,
// and the module is warned of where the refusal is sure (observed: BindingObservationTests.RefusedDerivedTables). Where it names
// what the project lacks, a procedure, function, trigger or query file may be created and fail when it runs, and the reason
// says so. Why: docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md.
public partial class RefusedObjectTests
{
    /// <summary>Every kind of module, and a query file.</summary>
    private static readonly string[] ModuleKinds = ["view", "inline", "multi", "scalar", "procedure", "trigger", "file"];

    /// <summary>Each refused form: its WITH (or none), its query of one column z, why SQL Server refuses it and what creates it.</summary>
    private static readonly (string With, string Query, string Why, string Remedy)[] RefusedForms =
    [
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT qty + 1 FROM dbo.item) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),

        // A multi-statement function inserts it by its RETURNS table's column list, which names no column of a source.
        ("", "SELECT * FROM (SELECT qty + 1 FROM dbo.item) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a) AS d", "its derived table d names a twice, which SQL Server refuses (error 8156)", "give one of the two another name with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS A) AS d", "its derived table d names A twice, which SQL Server refuses (error 8156)", "give one of the two another name with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id) AS d", "its derived table d names id twice, which SQL Server refuses (error 8156)", "give one of the two another name with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b) AS d (x, x)", "the column list of its derived table d names x twice, which SQL Server refuses (error 8156)", "name each column once"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b) AS d (x)", "the query of its derived table d has 2 columns and its column list names 1, which SQL Server refuses (error 8158)", "name each of the 2 columns in the list"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a) AS d (x, y)", "the query of its derived table d has 1 column and its column list names 2, which SQL Server refuses (error 8159)", "name the one column in the list"),
        ("", "SELECT 5 AS z FROM (VALUES (1)) AS v", "its VALUES list v has no name for column 1, which SQL Server refuses (error 8155)", "list the VALUES list's columns"),
        ("", "SELECT 5 AS z FROM (VALUES (1, 2)) AS v (a)", "the rows of its VALUES list v have 2 columns and its column list names 1, which SQL Server refuses (error 8158)", "name each of the 2 columns in the list"),
        ("", "SELECT 5 AS z FROM (VALUES (1, 2), (3)) AS v (a, b)", "the rows of its VALUES list v have different numbers of values, which SQL Server refuses (error 10709)", "give every row the same number of values"),
        ("WITH c AS (SELECT 1)", "SELECT 5 AS z FROM c", "its CTE c has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the CTE's columns"),
        ("WITH c AS (SELECT 1 AS a, 2 AS a)", "SELECT 5 AS z FROM c", "its CTE c names a twice, which SQL Server refuses (error 8156)", "give one of the two another name with AS, or list the CTE's columns"),
        ("WITH c (x, x) AS (SELECT 1, 2)", "SELECT 5 AS z FROM c", "the column list of its CTE c names x twice, which SQL Server refuses (error 8156)", "name each column once"),
        ("WITH c (x) AS (SELECT 1 AS a, 2 AS b)", "SELECT 5 AS z FROM c", "the query of its CTE c has 2 columns and its column list names 1, which SQL Server refuses (error 8158)", "name each of the 2 columns in the list"),
        ("WITH c (x, y) AS (SELECT 1 AS a)", "SELECT 5 AS z FROM c", "the query of its CTE c has 1 column and its column list names 2, which SQL Server refuses (error 8159)", "name the one column in the list"),
        ("WITH c AS (SELECT 1 UNION ALL SELECT 1 FROM c)", "SELECT 5 AS z FROM c", "its CTE c has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the CTE's columns"),

        // A CTE the statement doesn't read is checked all the same.
        ("WITH c AS (SELECT qty + 1 FROM dbo.item)", "SELECT 5 AS z FROM dbo.item", "its CTE c has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the CTE's columns"),
        ("WITH c (a) AS (SELECT id, qty FROM dbo.item)", "SELECT 5 AS z FROM dbo.item", "the query of its CTE c has 2 columns and its column list names 1, which SQL Server refuses (error 8158)", "name each of the 2 columns in the list"),
        ("", "SELECT 5 AS z WHERE EXISTS (SELECT * FROM (SELECT 1) AS d)", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM dbo.item AS i CROSS APPLY (SELECT 1) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS d) AS z", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT a FROM (SELECT 1 AS a, 2) AS e) AS d", "its derived table e has no name for column 2, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d WHERE EXISTS (SELECT 1 FROM dbo.item WHERE id = 1)", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),

        // A query that ends in FOR XML or FOR JSON is one column without a name, whatever its select list holds.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS b FROM dbo.item FOR JSON PATH) AS j", "its derived table j has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR XML RAW) AS h", "its derived table h has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR JSON PATH) AS j (a, b)", "the query of its derived table j has 1 column and its column list names 2, which SQL Server refuses (error 8159)", "name the one column in the list"),
        ("WITH c AS (SELECT id, qty FROM dbo.item FOR XML PATH)", "SELECT 5 AS z FROM c", "its CTE c has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the CTE's columns"),

        // FOR JSON gives each column a key, so it needs a name for each and each name once, PATH a name once; FOR XML or FOR JSON
        // after a set operation is refused as the text is parsed, over a missing table too.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc)", "the FOR JSON of its derived table j names a twice, which SQL Server refuses (error 13601)", "give one of the two another name with AS"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j", "the FOR JSON of its derived table j names a twice, which SQL Server refuses (error 13601)", "give one of the two another name with AS"),
        ("WITH c (doc) AS (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c", "the FOR JSON of its CTE c names a twice, which SQL Server refuses (error 13601)", "give one of the two another name with AS"),
        ("", "SELECT 5 AS z FROM (SELECT id + 1, qty AS a, id AS a FROM dbo.item FOR JSON PATH) AS j (doc)", "the FOR JSON of its derived table j has no name for column 1, which SQL Server refuses (error 13605)", "name it with AS"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a, id + 1 FROM dbo.item FOR JSON PATH) AS j (doc)", "the FOR JSON of its derived table j has no name for column 3, which SQL Server refuses (error 13605)", "name it with AS"),
        ("", "SELECT 5 AS z FROM (SELECT id + 1, qty FROM dbo.item FOR JSON AUTO) AS j (doc)", "the FOR JSON of its derived table j has no name for column 1, which SQL Server refuses (error 13605)", "name it with AS"),
        ("", "SELECT 5 AS z FROM (SELECT id FROM dbo.item UNION ALL SELECT qty FROM dbo.item FOR XML PATH) AS h (doc)", "its derived table h has FOR XML after a set operation, which SQL Server refuses (error 1086)", "put the set operation in a derived table of its own, and FOR XML on a query over it"),
        ("WITH c (doc) AS (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c", "its CTE c has FOR JSON after a set operation, which SQL Server refuses (error 1086)", "put the set operation in a derived table of its own, and FOR JSON on a query over it"),
        ("", "SELECT 5 AS z FROM (SELECT id FROM dbo.nowhere UNION ALL SELECT qty FROM dbo.item FOR XML PATH) AS h (doc)", "its derived table h has FOR XML after a set operation, which SQL Server refuses (error 1086)", "put the set operation in a derived table of its own, and FOR XML on a query over it"),

        // Parentheses around the query change nothing.
        ("", "SELECT 5 AS z FROM ((SELECT id AS a FROM dbo.item FOR XML PATH)) AS j", "its derived table j has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("", "SELECT 5 AS z FROM ((SELECT id AS a FROM dbo.item FOR JSON PATH)) AS j (a, b)", "the query of its derived table j has 1 column and its column list names 2, which SQL Server refuses (error 8159)", "name the one column in the list"),
        ("", "SELECT 5 AS z FROM ((SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH)) AS j", "the FOR JSON of its derived table j names a twice, which SQL Server refuses (error 13601)", "give one of the two another name with AS"),
        ("", "SELECT 5 AS z FROM ((SELECT id + 1, qty FROM dbo.item FOR JSON PATH)) AS j (doc)", "the FOR JSON of its derived table j has no name for column 1, which SQL Server refuses (error 13605)", "name it with AS"),
        ("", "SELECT j.doc AS z FROM ((SELECT id FROM dbo.item UNION ALL SELECT qty FROM dbo.item FOR XML PATH)) AS j (doc)", "its derived table j has FOR XML after a set operation, which SQL Server refuses (error 1086)", "put the set operation in a derived table of its own, and FOR XML on a query over it"),
    ];

    /// <summary>Each refused form in each kind.</summary>
    public static TheoryData<string, string, string, string, string> RefusedInEachKind { get; } = Crossed(RefusedForms);

    /// <summary>
    /// Forms each kind creates: a column list of the right length, the second query of a UNION unnamed, a column in parentheses, and
    /// a graph pseudo-column, which the server names after a column the model doesn't record.
    /// </summary>
    public static TheoryData<string, string, string> CreatedInEachKind { get; } = Crossed(
    [
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d (a)"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a) AS d (x, y)"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a UNION SELECT 2) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT (qty) FROM dbo.item) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT $node_id FROM dbo.person) AS d"),
        ("", "SELECT 5 AS z FROM (VALUES (1, 2), (3, 4)) AS v (a, b)"),
        ("WITH c (a) AS (SELECT 1)", "SELECT 5 AS z FROM c"),

        // FOR XML and FOR JSON give one column, which a list of one name names, whatever the select list holds.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS b FROM dbo.item FOR JSON PATH) AS j (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j (doc)"),
        ("", "SELECT 5 AS z FROM dbo.item AS i CROSS APPLY (SELECT i.id AS b, i.qty AS p FOR XML PATH(''), ROOT('div')) AS h (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR XML PATH, TYPE) AS h (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT * FROM dbo.item FOR XML AUTO) AS h (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR XML PATH) AS h (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT j.doc FROM (SELECT id, qty FROM dbo.item FOR JSON PATH) AS j (doc)) AS d"),
        ("WITH c (doc) AS (SELECT id, qty FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c"),

        // FOR JSON AUTO takes a name twice, and its keys are compared exactly, so a and A are two.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON AUTO) AS j (doc)"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS A FROM dbo.item FOR JSON PATH) AS j (doc)"),

        // Reading FOR XML's one column, which is the text or xml its query builds.
        ("", "SELECT h.doc AS z FROM dbo.item AS i CROSS APPLY (SELECT i.id AS b, i.qty AS p FOR XML PATH(''), ROOT('div')) AS h (doc)"),
        ("WITH c (doc) AS (SELECT id, qty FROM dbo.item FOR XML PATH, TYPE)", "SELECT c.doc AS z FROM c"),
        ("", "SELECT j.doc AS z FROM ((SELECT id AS a, qty AS b FROM dbo.item FOR XML PATH)) AS j (doc)"),
        ("WITH c (doc) AS ((SELECT id, qty FROM dbo.item FOR XML PATH, TYPE))", "SELECT c.doc AS z FROM c"),
    ]);

    /// <summary>
    /// Forms whose refused derived table or CTE names what the project lacks: the server may refuse the module for it, or create it
    /// and fail when it runs (observed: A_derived_table_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs).
    /// </summary>
    public static TheoryData<string, string, string, string, string> NotSureInEachKind { get; } = Crossed(
    [
        ("", "SELECT 5 AS z FROM (SELECT 1 FROM dbo.nowhere) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
        ("WITH c AS (SELECT 1 AS a, 2 AS a FROM dbo.nowhere)", "SELECT 5 AS z FROM c", "its CTE c names a twice, which SQL Server refuses (error 8156)", "give one of the two another name with AS, or list the CTE's columns"),
        ("", "SELECT 5 AS z FROM dbo.nowhere AS n CROSS JOIN (SELECT 1) AS d", "its derived table d has no name for column 1, which SQL Server refuses (error 8155)", "name it with AS, or list the derived table's columns"),
    ]);

    [Theory]
    [MemberData(nameof(RefusedInEachKind))]
    public void A_module_whose_derived_table_cte_or_values_list_sql_server_refuses_is_unknown_and_warned_of(string kind, string with, string query, string why, string remedy)
    {
        var (outcome, reader) = InKind(kind, with, query, "Latin1_General_100_CI_AS", null);
        var doc = outcome.Expected();
        var (name, noun) = Named(kind);

        if (kind == "trigger")
        {
            var fired = Assert.Single(doc.Unknowns, u => u.Object == reader);
            Assert.Contains($"SQL Server refuses to create the project's trigger dbo.m on dbo.audit (defined.sql:1:1): {why}. As written, that trigger never exists", fired.Detail, StringComparison.Ordinal);
        }
        else
        {
            var detail = $"{name}: {why}, so the {noun}; {remedy}.";
            Assert.Contains(doc.Unknowns, u => u.Object == reader && u.Detail == detail);
            if (kind is "procedure" or "file")
                Assert.Null(Object(doc, reader).Results);
        }

        if (kind == "file")
        {
            Assert.Empty(Refusals(outcome));
            return;
        }

        var warning = Assert.Single(Refusals(outcome));
        Assert.Equal($"{name}: {why}, so the {noun}; {remedy}.", warning.Message);
        Assert.Equal(("defined.sql", 1, 1), Where(warning));
    }

    [Theory]
    [MemberData(nameof(CreatedInEachKind))]
    public void A_module_whose_derived_tables_and_ctes_name_each_column_once_is_typed_and_not_warned_of(string kind, string with, string query)
    {
        var (outcome, reader) = InKind(kind, with, query, "Latin1_General_100_CI_AS", null);
        var doc = outcome.Expected();

        Assert.Empty(Refusals(outcome));
        if (kind == "trigger")
        {
            // A trigger that is created and returns a result set rightly leaves its writer unknown; what matters is
            // that nothing says it is refused.
            Assert.All(doc.Unknowns.Where(u => u.Object == reader), u => Assert.DoesNotContain("refuse", u.Detail, StringComparison.Ordinal));
        }
        else
        {
            Assert.DoesNotContain(doc.Unknowns, u => u.Object == reader);
        }
    }

    [Theory]
    [MemberData(nameof(NotSureInEachKind))]
    public void A_module_whose_refused_derived_table_names_what_the_project_lacks_is_unknown_and_not_warned_of(string kind, string with, string query, string why, string remedy)
    {
        // The server refuses a view or inline function either way; any other kind it may create, and the call then fails when it
        // reaches the statement. Nothing says it cannot be created where it may be.
        var (outcome, reader) = InKind(kind, with, query, "Latin1_General_100_CI_AS", null);
        var doc = outcome.Expected();
        var (name, noun) = Named(kind);
        var said = Assert.Single(doc.Unknowns, u => u.Object == reader).Detail;

        Assert.Empty(Refusals(outcome));
        switch (kind)
        {
            case "view" or "inline":
                Assert.Equal($"{name}: {why}, if it doesn't first refuse a name the project doesn't create; either way the {noun}; {remedy}.", said);
                break;
            case "trigger":
                Assert.Contains($"the project's trigger dbo.m on dbo.audit (defined.sql:1:1) is either refused by SQL Server or fails when it reaches the statement at defined.sql:1:", said, StringComparison.Ordinal);
                Assert.Contains($": {why}.", said, StringComparison.Ordinal);
                break;
            case "file":
                Assert.Matches($"^queries/q\\.sql: {Escaped(why)}, but it also names something that may not exist, so SQL Server either refuses to run the file or fails when it reaches the statement at queries/q\\.sql:1:1; {Escaped(remedy)}\\.$", said);
                break;
            default:
                Assert.Matches($"^{Escaped(name)}: {Escaped(why)}, but it also names something that may not exist when it is created, so SQL Server either refuses to create the {(kind == "procedure" ? "procedure" : "function")} or creates it and fails when it reaches the statement at defined\\.sql:1:\\d+; {Escaped(remedy)}\\.$", said);
                break;
        }
    }

    [Theory]
    // The server's order (observed: Where_several_derived_tables_are_refused_the_server_reports_one_first).
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d CROSS JOIN (SELECT 1) AS e", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1) AS e CROSS JOIN (SELECT 1 AS a, 1 AS a) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS e) AS z FROM (SELECT 1 AS a, 1 AS a) AS d", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS e) AS z WHERE EXISTS (SELECT * FROM (SELECT 1 AS a, 1 AS a) AS d)", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1 AS a, 1 AS a) AS d) AS z FROM dbo.item GROUP BY qty HAVING EXISTS (SELECT * FROM (SELECT 1) AS e)", 8155)]
    [InlineData("", "SELECT 5 AS z FROM dbo.item JOIN (SELECT 1 AS a, 1 AS a) AS d ON EXISTS (SELECT * FROM (SELECT 1) AS e)", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 FROM (SELECT 1 AS a, 1 AS a) AS e) AS d", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d UNION ALL SELECT 6 FROM (SELECT 1) AS e", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1, 2 AS a, 3 AS a) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a, 3) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b, 3 AS c) AS d (x, x)", 8158)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a) AS d (x, x)", 8159)]
    [InlineData("WITH c AS (SELECT 1)", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d CROSS JOIN c", 8155)]
    [InlineData("WITH a AS (SELECT 1), a AS (SELECT 2 AS x)", "SELECT 5 AS z FROM a", 8155)]
    [InlineData("WITH a AS (SELECT 1 AS x), a AS (SELECT 2)", "SELECT 5 AS z FROM a", 239)]
    [InlineData("WITH c (a) AS (SELECT 1 AS x, 2 AS y FROM (SELECT 1) AS d)", "SELECT 5 AS z FROM c", 8155)]
    public void Where_several_derived_tables_are_refused_the_warning_names_the_one_sql_server_reports(string with, string query, int error)
    {
        foreach (var kind in new[] { "view", "procedure" })
            Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind(kind, with, query, "Latin1_General_100_CI_AS", null).Outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d; SELECT 5 AS z FROM (SELECT 1) AS e;", 8156)]
    [InlineData("SELECT 1 AS one; RETURN; SELECT 5 AS z FROM (SELECT 1) AS d;", 8155)]
    [InlineData("IF 1 = 0 SELECT 5 AS z FROM (SELECT 1) AS d; SELECT 1 AS one;", 8155)]
    [InlineData("DECLARE @t TABLE (a int); SELECT 5 AS z FROM (SELECT * FROM @t AS x CROSS JOIN @t AS y) AS d;", 8156)]
    [InlineData("DECLARE @p int = 1; SELECT 5 AS z FROM (SELECT @p) AS d;", 8155)]
    [InlineData("MERGE dbo.audit AS t USING (SELECT 1) AS s ON 1 = 0 WHEN NOT MATCHED THEN INSERT (id) VALUES (1);", 8155)]
    public void A_procedure_is_warned_of_for_a_derived_table_wherever_it_stands(string body, int error)
    {
        // Observed: A_procedure_is_refused_for_a_derived_table_wherever_it_stands_unless_its_names_wait_until_it_runs.
        var (outcome, reader) = InKind("procedure", "", body.TrimEnd(';'), "Latin1_General_100_CI_AS", null);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        Assert.Null(Object(outcome.Expected(), reader).Results);
    }

    [Theory]
    // A table the procedure creates, or one it doesn't: it is created, and fails when the statement runs.
    [InlineData("CREATE TABLE #w (a int); SELECT 5 AS z FROM (SELECT 1 FROM #w) AS d")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 FROM #w) AS d")]
    public void A_procedure_whose_refused_derived_table_reads_a_temporary_table_is_not_warned_of(string body)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", null);

        Assert.Empty(Refusals(outcome));
        Assert.Contains("either refuses to create the procedure or creates it and fails when it reaches the statement at", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS A) AS d")]
    [InlineData("Latin1_General_100_CS_AS", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS A) AS d")]
    [InlineData("Latin1_General_100_CS_AS", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b) AS d (x, X)")]
    public void A_derived_table_whose_names_the_collation_tells_apart_or_may_is_typed_and_not_warned_of(string? collation, string query)
    {
        // Under a collation that heeds case, a and A are two; under one neither the project nor the config file names, they may be,
        // and a database that tells them apart creates the module, as the binder lists it (decision 0220).
        var (outcome, reader) = InKind("procedure", "", query, collation, null);

        Assert.Empty(Refusals(outcome));
        Assert.DoesNotContain(outcome.Expected().Unknowns, u => u.Object == reader);
    }

    [Fact]
    public void A_procedure_whose_with_names_a_cte_twice_after_a_return_over_a_missing_table_is_not_said_to_be_refused()
    {
        // The server creates it (deferred name resolution) and it fails when it reaches the WITH: "cannot be created" was untrue.
        var (outcome, reader) = InKind("procedure", "", "SELECT 1 AS one; RETURN; WITH a AS (SELECT x FROM dbo.nowhere), a AS (SELECT 2 AS x) SELECT x FROM a", "Latin1_General_100_CI_AS", null);

        Assert.Empty(Refusals(outcome));
        Assert.Equal(
            "dbo.p1: its WITH names the CTE a twice, which SQL Server refuses (error 239), but it also names something that may not exist when it is created, so SQL Server either refuses to create the procedure or creates it and fails when it reaches its WITH; rename one of the two.",
            Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail);
    }

    /// <summary>
    /// Each construct a level refuses at CREATE that types nothing in its place, a query of column z that holds it, the least level
    /// that has it, the error, and how the construct is named.
    /// </summary>
    public static TheoryData<string, int, string, string> LevelRefusals { get; } = new()
    {
        { "SELECT 5 AS z FROM dbo.item WHERE REGEXP_LIKE(label, N'a')", 170, "195", "REGEXP_LIKE" },
        { "SELECT 5 AS z FROM dbo.item WINDOW w AS (ORDER BY id)", 160, "102", "WINDOW" },
        { "SELECT 5 AS z FROM dbo.item WHERE TRY_CONVERT(int, label) = 1", 110, "195", "TRY_CONVERT" },
        { "SELECT 5 AS z FROM (SELECT 1) AS d WHERE REGEXP_LIKE(N'a', N'a')", 170, "195", "REGEXP_LIKE" },
    };

    [Theory]
    [MemberData(nameof(LevelRefusals))]
    public void A_module_holding_what_its_level_refuses_at_create_is_unknown_and_warned_of_below_that_level(string query, int from, string error, string construct)
    {
        // Refused at CREATE in every kind, over a missing table too, before a derived table's error (observed:
        // What_a_level_refuses_is_refused_at_create_before_anything_else); typed from its level on.
        foreach (var kind in ModuleKinds)
        {
            var (name, noun) = Named(kind);
            var below = InKind(kind, "", query, null, from - 10);
            var detail = $"{name}: {construct} needs compatibility level {from}; at the config file's compatibilityLevel, {from - 10}, SQL Server refuses it (error {error}), so the {noun}; raise the database's compatibility level to {from}, or write it without {construct}.";
            if (kind == "trigger")
                Assert.Contains($"SQL Server refuses to create the project's trigger dbo.m on dbo.audit (defined.sql:1:1): {construct} needs compatibility level {from}", Assert.Single(below.Outcome.Expected().Unknowns, u => u.Object == below.Reader).Detail, StringComparison.Ordinal);
            else
                Assert.Contains(below.Outcome.Expected().Unknowns, u => u.Object == below.Reader && u.Detail == detail);
            if (kind == "file")
                Assert.Empty(Refusals(below.Outcome));
            else
                Assert.Equal(detail, Assert.Single(Refusals(below.Outcome)).Message);

            if (query.Contains("(SELECT 1) AS d", StringComparison.Ordinal))
                continue;
            var at = InKind(kind, "", query, null, from);
            Assert.Empty(Refusals(at.Outcome));
            if (kind == "trigger")
                Assert.All(at.Outcome.Expected().Unknowns.Where(u => u.Object == at.Reader), u => Assert.DoesNotContain("refuse", u.Detail, StringComparison.Ordinal));
            else
                Assert.DoesNotContain(at.Outcome.Expected().Unknowns, u => u.Object == at.Reader);
        }
    }

    private static string Escaped(string text) => System.Text.RegularExpressions.Regex.Escape(text);

    private static TheoryData<string, string, string, string, string> Crossed((string With, string Query, string Why, string Remedy)[] forms)
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var kind in ModuleKinds)
        {
            foreach (var (with, query, why, remedy) in forms)
                data.Add(kind, with, query, why, remedy);
        }

        return data;
    }

    private static TheoryData<string, string, string> Crossed((string With, string Query)[] forms)
    {
        var data = new TheoryData<string, string, string>();
        foreach (var kind in ModuleKinds)
        {
            foreach (var (with, query) in forms)
                data.Add(kind, with, query);
        }

        return data;
    }

    /// <summary>The name a reason gives the module of <paramref name="kind"/>, and what its refusal means for it.</summary>
    private static (string Name, string Noun) Named(string kind) => kind switch
    {
        "view" => ("dbo.m", "view cannot be created"),
        "inline" or "multi" or "scalar" => ("dbo.m", "function cannot be created"),
        "procedure" => ("dbo.p1", "procedure cannot be created"),
        "trigger" => ("dbo.m", "trigger cannot be created"),
        _ => ("queries/q.sql", "file cannot be run"),
    };

    /// <summary>
    /// Inference of <paramref name="with"/> and <paramref name="query"/> put in a module of <paramref name="kind"/> (or a query
    /// file), over the standard tables, under <paramref name="collation"/> and at <paramref name="level"/>; with the id of what
    /// reads it: the procedure or query file itself, or a procedure that reads the view or function, or writes the trigger's table.
    /// <paramref name="more"/> is more of the project's SQL, if any.
    /// </summary>
    private static (Outcome<IrDocument> Outcome, string Reader) InKind(string kind, string with, string query, string? collation, int? level, string? more = null, IReadOnlyList<string>? files = null)
    {
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        foreach (var (i, file) in (files ?? []).Index())
            dir.File($"more{i}.sql", file);
        if (more is not null)
            dir.File("more.sql", more);
        dir.File("graph.sql", "CREATE TABLE dbo.person (id int NOT NULL) AS NODE;");
        var q = $"{with} {query}".Trim();
        var (definition, read) = kind switch
        {
            "view" => ($"CREATE VIEW dbo.m AS {q};", "SELECT * FROM dbo.m;"),
            "inline" => ($"CREATE FUNCTION dbo.m() RETURNS TABLE AS RETURN {q};", "SELECT * FROM dbo.m();"),
            "multi" => ($"CREATE FUNCTION dbo.m() RETURNS @r TABLE (z int NOT NULL) AS BEGIN {with} INSERT INTO @r (z) {query}; RETURN; END;", "SELECT * FROM dbo.m();"),
            "scalar" => ($"CREATE FUNCTION dbo.m() RETURNS int AS BEGIN DECLARE @r TABLE (z int); {with} INSERT INTO @r (z) {query}; RETURN 1; END;", "SELECT dbo.m() AS v;"),
            "procedure" => ("", $"{q};"),
            "trigger" => ($"CREATE TRIGGER dbo.m ON dbo.audit AFTER INSERT AS {q};", "INSERT INTO dbo.audit (id) VALUES (1); SELECT 1 AS done;"),
            _ => ("", "SELECT 1 AS one;"),
        };
        if (kind == "procedure")
        {
            dir.File("defined.sql", $"CREATE PROCEDURE dbo.p1 AS {read}");
        }
        else
        {
            if (definition.Length > 0)
                dir.File("defined.sql", definition);
            dir.File("p1.sql", $"CREATE PROCEDURE dbo.p1 AS {read}");
        }

        List<QueryFile> queries = kind == "file" ? [QueryFileReader.Parse(SourceLines.WithLineFeeds($"{q};"), "queries/q.sql").Expected()] : [];
        var project = SqlProject.Load(dir.Path, collation, compatibilityLevel: level, queries: queries);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        var selected = kind == "file" ? [] : project.Select([ObjectPattern.Parse("dbo.p*")]).Procedures;
        var outcome = (queries.Count > 0 ? project.WithQueries(dir.Path, queries) : project).Infer(selected, HaruspexConfig.None("."));
        return (outcome, kind == "file" ? "queries/q.sql" : "dbo.p1");
    }
}
