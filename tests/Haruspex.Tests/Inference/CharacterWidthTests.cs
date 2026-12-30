using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Inference;

/// <summary>
/// How long a string is that LEFT, RIGHT, SUBSTRING, STUFF, UPPER or LOWER makes, whose collation decides how wide a character
/// may be (decision 0243). CutStringObservationTests holds every claim here against SQL Server.
/// </summary>
public class CharacterWidthTests
{
    private const string SingleByte = "Latin1_General_100_CI_AS";
    private const string Utf8 = "Latin1_General_100_CI_AS_SC_UTF8";
    private const string Japanese = "Japanese_CI_AS";
    private const string Japanese140 = "Japanese_XJIS_140_CI_AS";

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", 1, 1)]
    [InlineData("Latin1_General_100_BIN2", 1, 1)]
    [InlineData("Latin1_General_100_CI_AS_SC", 1, 2)]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", 8, 2)]
    [InlineData("Latin1_General_100_BIN2_UTF8", 8, 1)]
    [InlineData("Japanese_CI_AS", 2, 1)]
    [InlineData("Japanese_XJIS_140_CI_AS", 2, 4)]
    [InlineData("Japanese_XJIS_140_CI_AS_UTF8", 8, 4)]
    [InlineData("Japanese_XJIS_140_BIN2", 2, 1)]
    [InlineData("japanese_xjis_140_ci_as", 2, 4)]
    [InlineData("Indic_General_100_CI_AS", null, 1)]
    [InlineData("Latin1_General_100_CI_AS_UTF9", null, null)]
    [InlineData(null, null, null)]
    public void A_collation_says_how_wide_a_character_may_be(string? collation, int? inVarChar, int? inNVarChar) =>
        Assert.Equal(new CharacterWidths(inVarChar, inNVarChar), CharacterWidths.Of(collation));

    [Theory]
    [InlineData("left", "varchar(3)", "varchar(10)", "varchar(6)", "varchar(6)")]
    [InlineData("left_none", "varchar(1)", "varchar(1)", "varchar(1)", "varchar(1)")]
    [InlineData("left_national", "nvarchar(3)", "nvarchar(6)", "nvarchar(3)", "nvarchar(10)")]
    [InlineData("left_binary", "varchar(3)", "varchar(10)", "varchar(6)", "varchar(6)")]
    [InlineData("left_far", "nvarchar(1500)", "nvarchar(3000)", "nvarchar(1500)", "nvarchar(4000)")]
    [InlineData("substring_binary", "varbinary(3)", "varbinary(3)", "varbinary(3)", "varbinary(3)")]
    [InlineData("upper", "varchar(10)", "varchar(80)", "varchar(20)", "varchar(20)")]
    [InlineData("upper_wide", "varchar(5000)", "varchar(8000)", "varchar(8000)", "varchar(8000)")]
    [InlineData("upper_national", "nvarchar(10)", "nvarchar(10)", "nvarchar(10)", "nvarchar(10)")]
    [InlineData("stuff", "varchar(9)", "varchar(12)", "varchar(9)", "varchar(9)")]
    [InlineData("stuff_national", "nvarchar(4)", "nvarchar(5)", "nvarchar(4)", "nvarchar(9)")]
    [InlineData("stuff_wide", "varchar(1001)", "varchar(5002)", "varchar(2001)", "varchar(2001)")]
    [InlineData("own_collation", "varchar(3)", "varchar(3)", "varchar(3)", "varchar(3)")]
    [InlineData("collated_utf8", "varchar(10)", "varchar(10)", "varchar(10)", "varchar(10)")]
    [InlineData("month_name", "nvarchar(3)", "nvarchar(6)", "nvarchar(3)", "nvarchar(12)")]
    [InlineData("counted", "varchar(3)", "varchar(10)", "varchar(6)", "varchar(6)")]
    public void A_string_cut_by_characters_is_as_long_as_its_collation_s_widest(string form, string singleByte, string utf8, string japanese, string japanese140) =>
        Assert.Equal([singleByte, utf8, japanese, japanese140], new[] { SingleByte, Utf8, Japanese, Japanese140 }.Select(c => CutStrings.Claimed(form, c)));

    [Fact]
    public void A_string_s_collation_is_followed_through_what_it_is_read_from()
    {
        // Under UTF-8 a string of the database's collation cut to 3 characters is as long as it was, and one of a single-byte
        // collation is 3.
        string[] own = ["own_collation", "collated", "derived_own_collation", "derived_star", "recursive", "view_own_collation", "unpivoted", "selected_into_own_collation", "json_with_own_document",
            "json_with_collated_document", "json_with_collate", "subquery_in_subquery"];
        string[] database =
        [
            "literal", "variable", "sum", "cast_number", "is_null", "case_when", "called", "collated_default", "derived", "cte", "united", "view", "view_sum", "inline_function",
            "table_function", "values_list", "split", "json_with", "json_with_collate_utf8", "json_with_collate_default", "pivoted", "table_variable", "temporary_collated_default", "selected_into", "selected_into_literal",
            "subquery", "subquery_united", "subquery_counted", "subquery_or_literal", "tested_exists", "tested_other_collation", "tested_in_subquery", "tested_simply",
        ];

        // Inside ISNULL a length that isn't known is unknown, so these are.
        Assert.All(own, form => Assert.Equal((form, "varchar(3)"), (form, CutStrings.ClaimedInside(form, Utf8))));
        Assert.All(database, form => Assert.Equal((form, form is "sum" or "view_sum" ? "varchar(11)" : "varchar(10)"), (form, CutStrings.ClaimedInside(form, Utf8))));
        Assert.Equal("nvarchar(3)", CutStrings.ClaimedInside("json_key", Utf8));
    }

    [Theory]
    [InlineData(SingleByte, CatalogCollations.DatabaseDefault, "nvarchar(3)", "varchar(3)")]
    [InlineData(Utf8, CatalogCollations.DatabaseDefault, "nvarchar(6)", "varchar(9)")]
    [InlineData(Utf8, CatalogCollations.Latin1, "nvarchar(3)", "unknown")]
    [InlineData(Japanese140, CatalogCollations.Contained, "nvarchar(6)", "unknown")]
    [InlineData(null, CatalogCollations.Latin1, "nvarchar(3)", "unknown")]
    [InlineData(null, CatalogCollations.DatabaseDefault, "unknown", "unknown")]
    [InlineData(SingleByte, null, "unknown", "varchar(3)")]
    [InlineData(Utf8, null, "unknown", "unknown")]
    public void The_names_unpivot_gives_are_as_wide_as_the_catalog_s_collation_allows(string? collation, string? catalog, string names, string asBytes)
    {
        // Observed: The_names_unpivot_gives_are_of_the_catalog_s_collation. Inside ISNULL a length that isn't known is unknown, as
        // a conversion's is where the database's collation gives another width.
        string Inside(string form) => CutStrings.Sql(CutStrings.Infer($"SELECT ISNULL({CutStrings.OfNames[form].String}, '') AS x {CutStrings.OfNames[form].From}", collation, catalog: catalog));

        Assert.Equal((names, asBytes), (Inside("names"), Inside("names_as_bytes")));
    }

    [Theory]
    [InlineData("LEFT((SELECT {0}), 9)")]
    [InlineData("LEFT(IIF(c.i = 1, (SELECT {0}), 'a'), 9)")]
    [InlineData("LEFT((SELECT CASE WHEN c.i IS NULL THEN 'a' ELSE {0} END), 9)")]
    public void A_subquery_inside_many_others_is_typed_once(string level)
    {
        // Each level reads the collation of the one inside it. Typing each again for that would take 2 to the 24th typings, and what
        // a condition proves, or a string whose length doesn't matter, must not make it a new question.
        var text = "c.c1";
        for (var i = 0; i < 24; i++)
            text = level.Replace("{0}", text, StringComparison.Ordinal);

        Assert.Equal("varchar(3)", CutStrings.Sql(CutStrings.Infer($"SELECT ISNULL(LEFT({text}, 3), '') AS x FROM dbo.crate AS c", SingleByte)));
        Assert.Equal("int", CutStrings.Sql(CutStrings.Infer($"SELECT ISNULL(LEN(LEFT({text}, 3)), 0) AS x FROM dbo.crate AS c", SingleByte)));
    }

    public static TheoryData<string> NotFollowed { get; } = [.. CutStrings.NotFollowed];

    [Theory]
    [MemberData(nameof(NotFollowed))]
    public void A_string_that_may_have_either_of_two_collations_is_as_long_as_neither(string form)
    {
        var (before, text, from) = CutStrings.Forms[form];

        var doc = CutStrings.Infer($"{before} SELECT ISNULL({text}, 'abcdefgh') AS x {from}", Utf8);

        Assert.Equal("unknown", CutStrings.Sql(doc));
        Assert.Contains("its length depends on the collation of", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_columns_unpivoted_into_one_give_no_length_where_their_collations_differ() =>
        // The server refuses it (8167), so no width would be true.
        Assert.Equal("unknown", CutStrings.Sql(CutStrings.Infer("SELECT ISNULL(LEFT(q.w, 3), 'abcdefgh') AS x FROM (SELECT c.v, c.c1 FROM dbo.crate AS c) AS s UNPIVOT (w FOR k IN (v, c1)) AS q", Utf8)));

    [Theory]
    [InlineData("inserted.c1", "varchar(3)")]
    [InlineData("deleted.c1", "varchar(3)")]
    [InlineData("inserted.v", "varchar(10)")]
    public void An_output_column_has_its_table_s_collation(string column, string sql) =>
        // Observed: An_output_column_has_its_table_s_collation.
        Assert.Equal(sql, CutStrings.Sql(CutStrings.Infer($"UPDATE dbo.crate SET i = 1 OUTPUT LEFT({column}, 3) AS x", Utf8)));

    [Theory]
    [InlineData("national_collated", SingleByte, "unknown")]
    [InlineData("national_collated", Utf8, "unknown")]
    [InlineData("bytes_collated", SingleByte, "varchar(3)")]
    [InlineData("json_document_collated", SingleByte, "varchar(3)")]
    [InlineData("json_document_collated", Utf8, "unknown")]
    [InlineData("json_document_collated_utf8", SingleByte, "unknown")]
    [InlineData("json_document_collated_utf8", Utf8, "varchar(10)")]
    [InlineData("json_national_collate", Utf8, "varchar(10)")]
    public void A_collate_over_a_national_string_may_leave_it_its_own_utf8_or_other_code_page(string form, string collation, string sql) =>
        Assert.Equal(sql, CutStrings.ClaimedInside(form, collation));

    [Theory]
    [InlineData("c.v COLLATE Latin1_General_100_CI_AS_SC", "varchar(3)")]
    [InlineData("c.n COLLATE Latin1_General_100_CI_AS_SC", "unknown")]
    [InlineData("c.n COLLATE Greek_CI_AS", "varchar(3)")]
    [InlineData("c.n COLLATE DATABASE_DEFAULT", "varchar(10)")]
    public void A_document_s_collate_counts_where_it_changes_more_than_utf8_or_the_document_is_a_varchar(string document, string sql) =>
        Assert.Equal(sql, CutStrings.Sql(CutStrings.Infer($"SELECT ISNULL(LEFT(q.a, 3), '') AS x FROM dbo.crate AS c CROSS APPLY OPENJSON({document}) WITH (a varchar(10)) AS q", Utf8)));

    [Fact]
    public void An_openjson_column_has_the_collation_written_after_it_or_its_document_s()
    {
        // In a single-byte database a column under UTF-8 is as wide as UTF-8 makes it, whatever its document's collation.
        Assert.Equal("varchar(10)", CutStrings.Claimed("json_with_collate_utf8", SingleByte));
        Assert.Equal("varchar(80)", CutStrings.Sql(CutStrings.Infer("SELECT UPPER(q.a) AS x FROM OPENJSON(N'{\"a\":\"b\"}') WITH (a varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS q", SingleByte)));

        // One that may be either's isn't known, so what is made from it isn't.
        Assert.Equal("unknown", CutStrings.Sql(CutStrings.Infer("SELECT ISNULL(LEFT(q.a, 3), 'abcdefgh') AS x FROM dbo.crate AS c CROSS APPLY OPENJSON(ISNULL(c.doc, N'{}')) WITH (a varchar(10)) AS q", Utf8)));
    }

    [Theory]
    [InlineData("STUFF(c.n, 5, 1073741823, N'xy')", "nvarchar(6)")]
    [InlineData("STUFF(c.n, 5, 1073741824, N'xy')", "unknown")]
    [InlineData("STUFF(c.n, 5, 2147483647, N'xy')", "unknown")]
    [InlineData("STUFF(c.v, 5, 2147483647, N'xy')", "unknown")]
    [InlineData("STUFF(c.n, 5, 2147483647, 'xy')", "unknown")]
    [InlineData("STUFF(c.v, 5, 2147483647, 'xy')", "varchar(6)")]
    public void Stuff_of_a_national_string_isn_t_followed_where_its_count_doubled_is_no_int(string call, string sql)
    {
        // Observed: Stuff_of_a_national_string_has_another_length_where_its_count_doubled_is_no_int.
        Assert.Equal(sql, CutStrings.Sql(CutStrings.Infer($"SELECT {call} AS x FROM dbo.crate AS c", SingleByte)));
        if (sql == "unknown")
            Assert.Equal(sql, CutStrings.Sql(CutStrings.Infer($"SELECT {call} AS x FROM dbo.crate AS c", null)));
    }

    [Theory]
    [InlineData("left", "varchar(10)")]
    [InlineData("left_national", "nvarchar(10)")]
    [InlineData("upper", "varchar(80)")]
    [InlineData("stuff", "varchar(12)")]
    [InlineData("parenthesised", "varchar(10)")]
    [InlineData("distinct", "varchar(10)")]
    public void A_result_s_own_column_is_as_long_as_the_widest_character_makes_it_where_the_collation_isn_t_known(string form, string sql) =>
        Assert.Equal(sql, CutStrings.Claimed(form, null));

    [Theory]
    [InlineData("left_none", "varchar(1)")]
    [InlineData("left_all", "varchar(10)")]
    [InlineData("left_past", "varchar(10)")]
    [InlineData("left_by_column", "varchar(10)")]
    [InlineData("upper_national", "nvarchar(10)")]
    [InlineData("stuff_nothing", "varchar(12)")]
    [InlineData("own_collation", "varchar(3)")]
    public void A_length_every_collation_gives_alike_is_claimed_without_one(string form, string sql) =>
        Assert.Equal(sql, CutStrings.Sql(CutStrings.Infer($"SELECT ISNULL({CutStrings.Forms[form].String}, '') AS x FROM dbo.crate AS c", null)));

    /// <summary>Everything that may cut the value again, or keep its type, before the caller has it.</summary>
    public static TheoryData<string> Inside { get; } =
    [
        "SELECT ISNULL(LEFT(c.v, 3), 'abcdefgh') AS x FROM dbo.crate AS c",
        "SELECT LEFT(c.v, 3) + 'a' AS x FROM dbo.crate AS c",
        "SELECT TRIM(LEFT(c.v, 3)) AS x FROM dbo.crate AS c",
        "SELECT MAX(LEFT(c.v, 3)) AS x FROM dbo.crate AS c",
        "SELECT CASE WHEN c.i = 1 THEN LEFT(c.v, 3) ELSE 'abcdefgh' END AS x FROM dbo.crate AS c",
        "SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c UNION ALL SELECT 'abcdefgh'",
        "SELECT q.x FROM (SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c) AS q",
        "WITH q AS (SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c) SELECT q.x FROM q",
        "SELECT (SELECT LEFT(c.v, 3)) AS x FROM dbo.crate AS c",
        "SELECT q.x FROM dbo.cut AS q",
        "SELECT q.x FROM dbo.cut_rows() AS q",
        "SELECT LEFT(c.v, 3) AS x INTO #t FROM dbo.crate AS c; SELECT t.x FROM #t AS t",
        "UPDATE dbo.crate SET i = 1 OUTPUT LEFT(inserted.v, 3) AS x",
    ];

    [Theory]
    [MemberData(nameof(Inside))]
    public void Anywhere_else_it_is_unknown_and_says_to_declare_the_collation(string body)
    {
        const string More = """
            CREATE VIEW dbo.cut AS SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c;
            GO
            CREATE FUNCTION dbo.cut_rows() RETURNS TABLE AS RETURN (SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c);
            """;
        var doc = CutStrings.Infer(body, null, More);

        Assert.Equal("unknown", CutStrings.Sql(doc));
        var unknown = Assert.Single(doc.Unknowns);
        Assert.Contains("it may be 3 or up to 10", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("\"collation\"", unknown.Detail, StringComparison.Ordinal);
        Assert.NotEqual("unknown", CutStrings.Sql(CutStrings.Infer(body, Utf8, More)));
    }

    public static TheoryData<string> AnyLength { get; } = [.. CutStrings.AnyLength.Keys];

    [Theory]
    [MemberData(nameof(AnyLength))]
    public void What_reads_a_cut_string_for_no_string_is_claimed_alike_without_a_collation(string reader)
    {
        // Observed: What_reads_a_cut_string_for_a_number_or_a_date_is_of_one_type_under_every_collation.
        foreach (var cut in CutStrings.Cuts)
        {
            var body = CutStrings.Reading(reader, cut).Body();
            var without = CutStrings.Infer(body, null);
            var reasons = Reasons(without);

            Assert.NotEqual("unknown", CutStrings.Sql(without));
            foreach (var collation in (string[])[SingleByte, Utf8, Japanese, Japanese140])
            {
                // Without the collation it may be null for more reasons, and never for fewer.
                var known = CutStrings.Infer(body, collation);
                Assert.Equal((cut, collation, CutStrings.Claims(known)), (cut, collation, CutStrings.Claims(without)));
                Assert.Empty(Reasons(known).Except(reasons));
            }
        }

        static IReadOnlyList<string> Reasons(IrDocument doc) => [.. Assert.Single(IrNavigation.Fields(doc)).NullableBecause.Select(r => $"{r.Rule} {r.At}")];
    }

    [Fact]
    public void A_number_made_of_a_cut_string_goes_through_what_reads_it()
    {
        const string More = """
            CREATE FUNCTION dbo.crate_years() RETURNS TABLE AS RETURN (SELECT 2000 + TRY_CONVERT(int, RIGHT(c.v, 2)) AS x FROM dbo.crate AS c);
            """;

        Assert.All(
            (string[])
            [
                "SELECT q.x FROM dbo.crate_years() AS q",
                "SELECT 2000 + TRY_CONVERT(int, RIGHT(c.v, 2)) AS x INTO #t FROM dbo.crate AS c; SELECT t.x FROM #t AS t",
                "WITH q AS (SELECT 2000 + TRY_CONVERT(int, RIGHT(c.v, 2)) AS x FROM dbo.crate AS c) SELECT q.x FROM q",
            ],
            body => Assert.Equal("int", CutStrings.Sql(CutStrings.Infer(body, null, More))));
    }

    [Theory]
    [InlineData("CAST(LEFT(c.v, 3) AS varchar(20))")]
    [InlineData("CAST(LEFT(c.v, 3) AS nvarchar(20))")]
    [InlineData("CONVERT(varbinary(20), LEFT(c.v, 3))")]
    [InlineData("LEN(ISNULL(LEFT(c.v, 3), 'abcdefgh'))")]
    [InlineData("LEN(REPLACE(LEFT(c.v, 3), 'a', 'bb'))")]
    [InlineData("LEN(CASE WHEN c.i = 1 THEN LEFT(c.v, 3) ELSE 'abcdefgh' END)")]
    [InlineData("LEN(CAST(LEFT(c.v, 3) AS varchar(2)))")]
    [InlineData("LEN((SELECT LEFT(c.v, 3)))")]
    [InlineData("TRY_CAST(ISNULL(NULLIF(LEFT(c.v, 3), ''), '0') AS int)")]
    [InlineData("NULLIF(LEFT(c.v, 3), '')")]
    [InlineData("LEFT(UPPER(c.v), 3)")]
    [InlineData("EDIT_DISTANCE(LEFT(c.v, 3), 'abc')")]
    public void A_reader_not_on_the_list_is_unknown_over_a_length_the_collation_decides(string expression)
    {
        var doc = CutStrings.Infer($"SELECT {expression} AS x FROM dbo.crate AS c", null);

        Assert.Equal("unknown", CutStrings.Sql(doc));
        Assert.Contains("depends on the collation of", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("LEN(LEFT(c.v, IIF(1 = 1, 2, c.i)))")]
    [InlineData("TRY_CAST(STUFF(c.n, 5, 1073741824, N'xy') AS int)")]
    public void A_length_unknown_for_another_reason_leaves_what_reads_it_unknown(string expression)
    {
        foreach (var collation in (string?[])[null, SingleByte, Utf8])
        {
            var doc = CutStrings.Infer($"SELECT {expression} AS x FROM dbo.crate AS c", collation);
            Assert.Equal("unknown", CutStrings.Sql(doc));
            Assert.DoesNotContain("depends on the collation", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Where_the_database_s_collation_is_known_the_reason_says_to_collate_the_string()
    {
        var unknown = Assert.Single(CutStrings.Infer("CREATE TABLE #t (v varchar(10)); SELECT ISNULL(LEFT(t.v, 3), 'abcdefgh') AS x FROM #t AS t", Utf8).Unknowns);

        Assert.Contains("a COLLATE after the string", unknown.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("config file", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_for_json_result_s_own_value_is_claimed_and_a_nested_query_s_is_not()
    {
        var own = CutStrings.Infer("SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c FOR JSON PATH", null);
        var nested = CutStrings.Infer("SELECT (SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c FOR JSON PATH) AS j", null);

        Assert.Empty(own.Unknowns);
        Assert.Single(nested.Unknowns);
    }

    [Fact]
    public void A_table_that_receives_the_rows_holds_no_widest_length_and_a_wrapper_passes_it_on()
    {
        const string Callee = "CREATE PROCEDURE dbo.inner_form AS SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c;";

        // The insert converts each value to the table's own type, which is what a read of it gives.
        Assert.Equal("varchar(2)", CutStrings.Sql(CutStrings.Infer("DECLARE @t TABLE (x varchar(2)); INSERT @t EXEC dbo.inner_form; SELECT t.x FROM @t AS t", null, Callee)));
        Assert.Equal("varchar(10)", CutStrings.Sql(CutStrings.Infer("EXEC dbo.inner_form", null, Callee)));

        // So does a column SELECT … INTO made, whose type is the one it was made with.
        Assert.Equal("varchar(10)", CutStrings.Sql(CutStrings.Infer("SELECT CAST('a' AS varchar(10)) AS x INTO #t; INSERT #t EXEC dbo.inner_form; SELECT t.x FROM #t AS t", null, Callee)));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(2, true)]
    public void A_declared_result_set_is_said_to_cut_only_what_it_surely_may(int length, bool warns)
    {
        using var dir = new TempDirectory();
        dir.File("db/crate.sql", CutStrings.Tables);
        dir.File("db/forms.sql", $"CREATE PROCEDURE dbo.inner_form AS SELECT LEFT(c.v, 3) AS x FROM dbo.crate AS c;\nGO\nCREATE PROCEDURE dbo.form AS EXEC dbo.inner_form WITH RESULT SETS ((x varchar({length}) NOT NULL));");
        var project = Haruspex.Cli.SqlProject.Load(Path.Combine(dir.Path, "db"), null);
        var outcome = project.Infer(project.Procedures);

        Assert.Equal(warns ? ["HAR2104"] : [], outcome.Diagnostics.Select(d => d.Code.ToString()).Distinct());
    }

    /// <summary>
    /// A computed value's collation isn't followed, so its length in bytes says that the collation isn't known, never that none is declared: the
    /// column's is.
    /// </summary>
    [Fact]
    public void A_computed_value_of_a_declared_collation_says_its_collation_isn_t_known()
    {
        var doc = InferProcedure.InferUnder(
            SingleByte,
            "dbo.p",
            ("t.sql", "CREATE TABLE dbo.t (c varchar(10) COLLATE Latin1_General_CI_AS NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT UPPER(t.c) AS v FROM dbo.t AS t FOR JSON PATH;"));

        Assert.Contains("its collation isn't known", ZodEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
        Assert.Contains("its collation isn't known", JsonSchemaEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
        Assert.DoesNotContain("isn't declared", ZodEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
        Assert.DoesNotContain("isn't declared", JsonSchemaEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
    }
}
