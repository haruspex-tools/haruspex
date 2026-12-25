using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A name is taken for another only as the database's collation compares them (NameComparison, decision 0220): through scopes, in
// the module's schema before dbo, a CTE before a table, an alias among a FROM's. Where the collation can't settle the two and
// something further along may be meant instead, the reference is unknown. Each rule observed in
// BindingObservationTests.Collations.cs.
public partial class ConstructTests
{
    /// <summary>An inner and an outer table whose columns differ only in case and type, and a table of one name in two schemas.</summary>
    private const string Spellings = """
        CREATE TABLE dbo.inner_t (code int NOT NULL, id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE dbo.outer_t (Code varchar(20) NULL, ID varchar(30) NOT NULL);
        GO
        CREATE TABLE sales.orders (total int NOT NULL);
        GO
        CREATE TABLE dbo.Orders (total varchar(50) NULL);
        GO
        """;

    /// <summary>The first result's field <paramref name="name"/>, inferred from <paramref name="procedure"/> over <see cref="Spellings"/>.</summary>
    private static IrField Spelt(string? collation, string procedure, string name)
    {
        var doc = InferProcedure.InferUnder(collation, "*.*", ("tables.sql", Spellings), ("p.sql", procedure));
        return Assert.Single(Fields(doc), f => f.Name == name);
    }

    private static bool IsInt(IrField field) => field.Type is IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int32 };

    private static bool IsString(IrField field) => field.Type is IrScalar { Kind: IrScalarKind.String };

    private const string ThroughScopes = "CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) Code FROM dbo.inner_t) AS v FROM dbo.outer_t;";

    [Fact]
    public void A_column_through_scopes_is_the_inner_ones_where_case_is_ignored_and_the_outer_ones_where_it_counts()
    {
        Assert.True(IsInt(Spelt("Latin1_General_100_CI_AS", ThroughScopes, "v")));
        Assert.True(IsString(Spelt("Latin1_General_100_CS_AS", ThroughScopes, "v")));
        Assert.True(IsString(Spelt("Latin1_General_100_BIN2", ThroughScopes, "v")));
    }

    [Theory]
    // The outer V is never NULL and the inner v may be; the outer café may be NULL and the inner cafe is never. Which one is read is
    // the catalog's collation's to say, and where nothing says which that is, the column is unknown (rows 12 and 13 of the server's
    // answers, NameClaimObservationTests).
    [InlineData("Latin1_General_100_CS_AS", "SQL_Latin1_General_CP1_CI_AS", "V int NOT NULL", "v int NULL", "V", true)]
    [InlineData("Latin1_General_100_CS_AS", "Latin1_General_100_CI_AS_KS_WS_SC", "V int NOT NULL", "v int NULL", "V", true)]
    [InlineData("Latin1_General_100_CS_AS", "DATABASE_DEFAULT", "V int NOT NULL", "v int NULL", "V", false)]
    [InlineData("Latin1_General_100_CS_AS", null, "V int NOT NULL", "v int NULL", "V", null)]
    [InlineData("Latin1_General_100_CI_AS", null, "V int NOT NULL", "v int NULL", "V", true)]
    [InlineData("Latin1_General_100_CI_AI", "DATABASE_DEFAULT", "café int NULL", "cafe int NOT NULL", "café", false)]
    [InlineData("Latin1_General_100_CI_AI", "SQL_Latin1_General_CP1_CI_AS", "café int NULL", "cafe int NOT NULL", "café", null)]
    [InlineData("Latin1_General_100_CI_AI", null, "café int NULL", "cafe int NOT NULL", "café", null)]
    public void A_column_through_scopes_is_the_one_the_catalog_s_collation_reads(string collation, string? catalog, string outer, string inner, string read, bool? nullable)
    {
        var doc = InferProcedure.InferUnder(
            collation, catalog, "*.*", ("tables.sql", $"CREATE TABLE dbo.a ({outer});\nGO\nCREATE TABLE dbo.b ({inner});"), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT x.r FROM dbo.a CROSS APPLY (SELECT {read} AS r FROM dbo.b) AS x;"));

        var field = Assert.Single(Fields(doc));
        if (nullable is { } known)
        {
            Assert.True(IsInt(field));
            Assert.Equal(known, field.Nullable);
        }
        else
        {
            Assert.IsType<IrUnknownType>(field.Type);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Turkish_100_CI_AS")]
    // Where the collation is not known, or doesn't settle the two, the inner code may or may not be Code, and the outer Code is.
    public void A_column_through_scopes_is_unknown_where_the_collation_does_not_settle_the_inner_one(string? collation)
    {
        var doc = InferProcedure.InferUnder(collation, "*.*", ("tables.sql", Spellings), ("p.sql", ThroughScopes));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("Code", StringComparison.Ordinal) && u.Detail.Contains("code", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) CODE FROM dbo.inner_t) AS v FROM dbo.outer_t;", "Code")]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) Ab.code FROM dbo.inner_t AS ab) AS v FROM dbo.outer_t AS AB;", "AB")]
    // Where the collation is not known, it is assumed to ignore case or to count it for every ASCII name alike: CODE is then the
    // inner code where case is ignored, and no column where it counts, as the outer one differs only in case too (the server
    // refuses the procedure, 207). The same holds of a qualifier that differs only in case from an alias further out.
    public void A_name_that_differs_only_in_case_from_one_inner_and_one_outer_is_the_inner_one_where_the_collation_is_not_known(string procedure, string outer)
    {
        var field = Spelt(null, procedure, "v");

        Assert.True(IsInt(field), $"{outer}: {field.Type}");
    }

    [Fact]
    public void A_column_that_differs_only_in_case_from_a_temporary_tables_and_an_outer_tables_is_unknown_where_neither_collation_is_known()
    {
        // The temporary table's column is compared by the server's collation and the outer table's by the database's, which
        // need not agree: where the server ignores case and the database counts it, CODE is the temporary table's; where the
        // database ignores case and the server counts it, the outer table's.
        var field = Spelt(null, "CREATE PROCEDURE dbo.p AS CREATE TABLE #t (code int NOT NULL); SELECT (SELECT TOP (1) CODE FROM #t) AS v FROM dbo.outer_t;", "v");

        Assert.IsType<IrUnknownType>(field.Type);
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "CREATE TABLE dbo.ct (café varchar(11) NOT NULL);", "cafe")]
    [InlineData(null, "CREATE TABLE dbo.ct (code varchar(11) NOT NULL);", "Code")]
    // Another source of the same scope whose columns aren't known may have the name as written: café is not cafe where accents
    // count, so the server reads otherdb's cafe; where case counts, it reads otherdb's Code (observed on the reviewer's
    // container). So a column the collation only may take for the name is unknown beside it.
    public void A_column_the_collation_only_may_match_is_unknown_beside_a_source_whose_columns_are_not_known(string? collation, string table, string written)
    {
        var doc = InferProcedure.InferUnder(collation, "*.*", ("tables.sql", table), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {written} FROM dbo.ct CROSS JOIN otherdb.dbo.x;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Fact]
    public void A_qualifier_that_differs_only_in_case_from_an_inner_alias_is_unknown_where_an_outer_alias_is_spelt_as_written()
    {
        // With no collation, X may be the inner x where case is ignored, and is the outer X where it counts.
        var field = Spelt(null, "CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) X.code FROM dbo.inner_t AS x) AS v FROM dbo.outer_t AS X;", "v");

        Assert.IsType<IrUnknownType>(field.Type);
    }

    [Fact]
    public void A_name_that_differs_only_in_case_from_an_inner_and_an_outer_column_is_unknown_under_a_collation_haruspex_does_not_model()
    {
        // Turkish_100_CI_AS keeps I apart from i, so Id is the outer ID and not the inner id (observed on the reviewer's
        // container): the case-only narrowing holds only where the collation is not known.
        // Each table has the one column, so no other column the collation may take for the name hides the rule.
        var doc = InferProcedure.InferUnder(
            "Turkish_100_CI_AS",
            "*.*",
            ("tables.sql", "CREATE TABLE dbo.ti (id int NOT NULL);\nGO\nCREATE TABLE dbo.tu (ID varchar(30) NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) Id FROM dbo.ti) AS v FROM dbo.tu;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Theory]
    [InlineData("Tamazight_100_CI_AI")]
    [InlineData(null)]
    public void A_column_whose_name_is_a_letter_and_a_character_outside_ascii_may_be_the_letter_alone(string? collation)
    {
        // Under Tamazight_100_CI_AI, k° is one letter that the collation takes for k (observed: the inner k is read), so the outer
        // [k°] may not be the one read. A character outside ASCII next to an ASCII one may combine with it.
        var doc = InferProcedure.InferUnder(
            collation,
            "*.*",
            ("tables.sql", "CREATE TABLE dbo.i (k varchar(11) NOT NULL);\nGO\nCREATE TABLE dbo.o ([k°] int NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) [k°] FROM dbo.i) AS v FROM dbo.o;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Fact]
    public void A_column_whose_name_ends_in_a_long_vowel_mark_may_be_the_one_that_repeats_the_letter_before_it()
    {
        // Under Latin1_General_100_CI_AS the long-vowel mark ー repeats the letter before it, so [idー] is idd and the inner idd is
        // read (observed, r2-review's case): the outer [idー] may not be the one read.
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "*.*",
            ("tables.sql", "CREATE TABLE dbo.o ([idー] int NOT NULL);\nGO\nCREATE TABLE dbo.i (idd varchar(11) NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p1 AS SELECT (SELECT TOP (1) [idー] FROM dbo.i) AS v FROM dbo.o;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Fact]
    public void A_long_vowel_mark_after_a_character_that_may_stand_for_ascii_may_repeat_it()
    {
        // The long-vowel mark repeats whatever comes before it: under Latin1_General_100_CI_AS a full-width ａ is a, so [ａー] is aa
        // and the inner aa is read (observed, r2-review's case).
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "*.*",
            ("tables.sql", "CREATE TABLE dbo.fo ([ａー] int NOT NULL);\nGO\nCREATE TABLE dbo.fi (aa varchar(11) NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p2 AS SELECT (SELECT TOP (1) [ａー] FROM dbo.fi) AS v FROM dbo.fo;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    [Fact]
    public void Two_long_vowel_marks_in_a_row_may_each_repeat_the_letter_before_them()
    {
        // Under Latin1_General_100_CI_AS each ー repeats the character before it, so [aーー] is aaa and the inner aaa is read
        // (observed, r2-review's case).
        var doc = InferProcedure.InferUnder(
            "Latin1_General_100_CI_AS",
            "*.*",
            ("tables.sql", "CREATE TABLE dbo.lo ([aーー] int NOT NULL);\nGO\nCREATE TABLE dbo.li (aaa varchar(11) NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p3 AS SELECT (SELECT TOP (1) [aーー] FROM dbo.li) AS v FROM dbo.lo;"));

        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc)).Type);
    }

    private const string InSchemaOrDbo = "CREATE PROCEDURE sales.p AS SELECT total FROM Orders;";

    [Fact]
    public void A_name_in_a_procedure_is_dbos_where_its_schemas_object_differs_in_case_and_case_counts()
    {
        Assert.True(IsInt(Spelt("Latin1_General_100_CI_AS", InSchemaOrDbo, "total")));
        Assert.True(IsString(Spelt("Latin1_General_100_CS_AS", InSchemaOrDbo, "total")));
        Assert.IsType<IrUnknownType>(Spelt(null, InSchemaOrDbo, "total").Type);
    }

    private const string CteOrTable = "CREATE PROCEDURE sales.p AS WITH Orders AS (SELECT o.total FROM dbo.Orders AS o) SELECT total FROM orders;";

    [Fact]
    public void A_cte_hides_a_table_only_where_the_collation_takes_its_name_for_the_one_written()
    {
        Assert.True(IsString(Spelt("Latin1_General_100_CI_AS", CteOrTable, "total")));
        Assert.True(IsInt(Spelt("Latin1_General_100_CS_AS", CteOrTable, "total")));
        Assert.IsType<IrUnknownType>(Spelt(null, CteOrTable, "total").Type);
    }

    [Fact]
    public void Two_aliases_that_differ_only_in_case_are_two_where_case_counts()
    {
        // A case-insensitive database refuses the FROM (1011).
        var field = Spelt("Latin1_General_100_CS_AS", "CREATE PROCEDURE dbo.p AS SELECT o.total FROM dbo.Orders AS O CROSS JOIN sales.orders AS o;", "total");

        Assert.True(IsInt(field));
        Assert.False(field.Nullable);
    }

    [Fact]
    public void A_column_is_read_in_its_own_case_where_case_counts_or_is_not_known()
    {
        // Matched by case, code is the derived table's int that may be null; a case-insensitive database refuses the derived table
        // (8156), so nothing is claimed of it there.
        foreach (var collation in (string?[])["Latin1_General_100_CS_AS", null])
        {
            var field = Spelt(collation, "CREATE PROCEDURE dbo.p AS SELECT d.code FROM (SELECT CAST('x' AS varchar(10)) AS Code, CAST(NULL AS int) AS code) AS d;", "code");
            Assert.True(IsInt(field));
            Assert.True(field.Nullable);
        }
    }

    [Theory]
    [InlineData("SELECT (SELECT TOP (1) [code ] FROM dbo.inner_t) AS v FROM (SELECT o.Code AS [code ] FROM dbo.outer_t AS o) AS d;")]
    [InlineData("SELECT (SELECT TOP (1) code.id FROM dbo.inner_t AS [code ]) AS v FROM dbo.outer_t AS code;")]
    [InlineData("WITH [inner_t ] AS (SELECT t.id AS v FROM dbo.inner_t AS t) SELECT v FROM inner_t;")]
    [InlineData("WITH inner_t AS (SELECT t.id AS v FROM dbo.inner_t AS t) SELECT v FROM [inner_t ];")]
    [InlineData("SELECT d.v FROM (SELECT t.id AS [v ] FROM dbo.inner_t AS t) AS d;")]
    [InlineData("SELECT t.[id  ] AS v FROM dbo.inner_t AS t;")]
    // A name declared or written with trailing spaces is the one without them, under any collation: the inner column, the inner
    // alias, the CTE, each an int never null.
    public void A_name_declared_or_written_with_trailing_spaces_is_the_one_without(string query)
    {
        foreach (var collation in (string?[])["Latin1_General_100_CI_AS", "Latin1_General_100_CS_AS", null])
        {
            var field = Spelt(collation, $"CREATE PROCEDURE dbo.p AS {query}", "v");
            Assert.True(IsInt(field), $"{collation}: {field.Type}");
        }
    }

    private const string AccentedThroughScopes =
        "CREATE PROCEDURE dbo.p AS SELECT (SELECT TOP (1) [códe] FROM dbo.inner_t) AS v FROM (SELECT o.Code AS [códe] FROM dbo.outer_t AS o) AS d;";

    [Fact]
    // Under a collation that heeds accents, whether [códe] stands for code isn't modelled, and the outer [códe] is it.
    public void A_name_outside_ascii_is_unknown_where_it_may_be_an_inner_name_and_an_outer_one_is_it() =>
        Assert.IsType<IrUnknownType>(Spelt("Latin1_General_100_CI_AS", AccentedThroughScopes, "v").Type);

    [Fact]
    // Under a collation that ignores accents, [códe] is the inner code, which the server reads before any outer name (observed:
    // A_name_with_an_accent_is_the_inner_name_through_scopes_exactly_where_the_collation_folds_it).
    public void A_name_with_an_accent_is_the_inner_name_where_the_collation_folds_it_to_it() =>
        Assert.True(IsInt(Spelt("Latin1_General_100_CI_AI", AccentedThroughScopes, "v")));
}
