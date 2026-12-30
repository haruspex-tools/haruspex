using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A CHECK's set on a fixed-length column under a binary collation: exact, each item padded in the length's own unit, where the same set
/// on any other column is exact but for trailing spaces. Observed by
/// A_fixed_length_column_under_a_binary_collation_holds_each_item_padded_in_its_own_unit; decision 0273.
/// </summary>
public class FixedLengthSetTests
{
    private static IrDocument Selected(string column, string select = "t.c") => InferProcedure.Infer(
        "dbo.p",
        ("t.sql", $"CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, c {column}, v varchar(5) COLLATE Latin1_General_BIN2 NOT NULL CHECK (v IN ('ab', 'q')), n char(3) COLLATE Latin1_General_BIN2 NULL CHECK (n IN ('ab', 'q')));"),
        ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {select} AS c FROM dbo.t AS t;"));

    private static IrValueSet? Set(IrDocument doc)
    {
        AllTyped(doc);
        return Assert.IsType<IrScalar>(Field(doc, "c").Type).Facets?.Values;
    }

    private static void Holds(IrDocument doc, IrValueMatch match, params string[] items)
    {
        Assert.Equal(match, Set(doc)?.Match);
        Assert.Equal(items, Set(doc)!.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz', 'abcd'))", "ab |xyz")]
    [InlineData("char(3) COLLATE Japanese_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz'))", "ab |xyz")]
    [InlineData("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('', 'xyz'))", "   |xyz")]
    // é is two bytes in UTF-8, so one space fills char(3), and two é don't fit.
    [InlineData("char(3) COLLATE Latin1_General_100_BIN2_UTF8 NOT NULL CHECK (c IN (N'é', N'ab', N'éé'))", "é |ab ")]
    [InlineData("nchar(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN (N'é', N'xyz'))", "é  |xyz")]
    public void A_set_on_a_fixed_length_column_is_exact_with_its_padding(string column, string items) =>
        Holds(Selected(column), IrValueMatch.Exact, items.Split('|'));

    [Theory]
    [InlineData("char(3) COLLATE Latin1_General_BIN2 NULL CHECK (c IN ('ab', 'xyz'))")]
    [InlineData("varchar(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz'))")]
    public void A_set_on_a_column_that_may_be_trimmed_stays_exact_but_for_trailing_spaces(string column) =>
        Holds(Selected(column), IrValueMatch.Padded, "ab", "xyz");

    [Theory]
    [InlineData("CASE WHEN t.id > 0 THEN t.c ELSE t.v END")]
    [InlineData("COALESCE(CASE WHEN t.id > 0 THEN t.c END, t.v)")]
    [InlineData("ISNULL(NULLIF(t.v, 'x'), t.c)")]
    [InlineData("COALESCE(t.n, t.c)")]
    public void Beside_a_padded_set_an_exact_one_is_read_as_padded(string expression) =>
        Holds(Selected("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz'))", expression), IrValueMatch.Padded, "ab", "q", "xyz");

    [Theory]
    [InlineData("t.v")]
    [InlineData("t.n")]
    public void In_a_union_beside_a_padded_set_an_exact_one_is_read_as_padded(string other) =>
        Holds(Selected("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz'))", $"{other} AS c FROM dbo.t AS t UNION ALL SELECT t.c"), IrValueMatch.Padded, "ab", "q", "xyz");

    [Fact]
    public void A_set_no_item_of_which_fits_the_column_is_a_value_no_row_can_hold()
    {
        var doc = Selected("char(2) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c = 'abc')");

        Holds(doc, IrValueMatch.Exact);
        Assert.Contains("c: z.never()", ZodEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
        Assert.Contains("c: v.never()", ValibotEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
        Assert.Contains("c: never", TypesEmitter.Emit(doc).Expected(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_types_column_keeps_the_set_a_caller_may_send_unpadded()
    {
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("t.sql", "CREATE TYPE dbo.bands AS TABLE (band char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (band IN ('ab', 'xyz')));"),
            ("p.sql", "CREATE PROCEDURE dbo.p @b dbo.bands READONLY AS SELECT b.band FROM @b AS b;"));

        var sent = Assert.IsType<IrScalar>(doc.TableTypes["dbo.bands"].Columns.Single().Type);
        Assert.Equal(IrValueMatch.Padded, sent.Facets?.Values?.Match);
        Assert.Equal(["ab ", "xyz"], Assert.IsType<IrScalar>(Field(doc, "band").Type).Facets?.Values?.Items.Select(i => i.Text));
    }

    [Fact]
    public void A_baseline_that_held_the_set_as_padded_takes_the_exact_one_and_the_other_way_round_is_refused()
    {
        var now = Selected("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz'))");
        var before = WithSet(now, set => set.AsPadded());
        var wider = WithSet(now, set => set with { Items = [.. set.Items, new IrValue("q  ", IsString: true)] });

        Assert.Empty(IrFit.Of(before, now, new IrFitOptions()));
        Assert.Contains(IrFit.Of(now, before, new IrFitOptions()), f => f.Change.Kind is IrChangeKind.ValuesAdded or IrChangeKind.ValueMatchChanged);
        Assert.Contains(IrFit.Of(before, wider, new IrFitOptions()), f => f.Change.Kind == IrChangeKind.ValuesAdded);

        static IrDocument WithSet(IrDocument doc, Func<IrValueSet, IrValueSet> change) => doc with
        {
            Types = doc.Types.ToDictionary(t => t.Key, t => t.Value with
            {
                Fields = [.. t.Value.Fields.Select(f => f.Type is IrScalar { Facets: { Values: { } set } facets } scalar ? f with { Type = scalar with { Facets = facets with { Values = change(set) } } } : f)],
            }),
        };
    }

    /// <summary>
    /// Converted to a varchar, or to a longer char in a CASE or an ISNULL, the padding may go under the caller's ANSI_PADDING off, so each item is
    /// there with and without it, one of spaces alone with one. Observed: A_conversion_to_varchar_cuts_trailing_spaces_under_the_callers_ansi_padding_off.
    /// </summary>
    [Theory]
    [InlineData("CASE WHEN t.id < 4 THEN t.c ELSE 'none' END", " |   |ab|ab |none|xyz")]
    [InlineData("IIF(t.id < 4, t.c, 'none')", " |   |ab|ab |none|xyz")]
    [InlineData("CHOOSE(t.id, t.c, 'none')", " |   |ab|ab |none|xyz")]
    [InlineData("ISNULL(CASE WHEN t.id > 4 THEN 'none' END, t.c)", " |   |ab|ab |none|xyz")]
    [InlineData("COALESCE(CASE WHEN t.id < 4 THEN t.c END, 'none')", " |   |ab|ab |none|xyz")]
    [InlineData("CASE WHEN t.id < 4 THEN 'ab ' ELSE 'none' END", "ab|ab |none")]
    [InlineData("COALESCE(CASE WHEN t.id < 4 THEN 'ab ' END, 'none')", "ab|ab |none")]
    // A char as long beside it.
    [InlineData("CASE WHEN t.id < 4 THEN CAST(t.c AS char(3)) ELSE t.c END", " |   |ab|ab |xyz")]
    [InlineData("CASE WHEN t.id > 0 THEN CASE WHEN t.id < 4 THEN CAST(t.c AS char(3)) ELSE t.c END END", " |   |ab|ab |xyz")]
    // No conversion, or one that keeps every space.
    [InlineData("CASE WHEN t.id < 4 THEN t.c ELSE 'non' END", " |   |ab|ab |non|xyz")]
    [InlineData("CASE WHEN t.id < 4 THEN t.c END", "   |ab |xyz")]
    [InlineData("CASE WHEN t.id < 4 THEN t.c ELSE N'none' END", "   |ab |none|xyz")]
    public void A_set_converted_to_a_varchar_holds_each_item_with_and_without_its_padding(string select, string items) =>
        Holds(Selected("char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz', ''))", select), IrValueMatch.Exact, items.Split('|'));

    [Theory]
    [InlineData("varchar(3)", " |   |ab|ab |xyz")]
    [InlineData("varchar(9)", " |   |ab|ab |xyz")]
    // Not cut in this INSERT, but one of several rows of VALUES may be, and the two are read alike.
    [InlineData("varchar(max)", " |   |ab|ab |xyz")]
    [InlineData("nvarchar(9)", " |   |ab|ab |xyz")]
    [InlineData("char(3)", "   |ab |xyz")]
    [InlineData("char(5)", "     |ab   |xyz  ")]
    public void A_set_stored_in_a_table_variables_varying_column_holds_each_item_with_and_without_its_padding(string type, string items) =>
        Holds(
            InferProcedure.Infer(
                "dbo.p",
                ("t.sql", "CREATE TABLE dbo.t (c char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz', '')));"),
                ("p.sql", $"CREATE PROCEDURE dbo.p AS DECLARE @x TABLE (c {type} NOT NULL); INSERT @x SELECT t.c FROM dbo.t AS t; SELECT x.c FROM @x AS x;")),
            IrValueMatch.Exact,
            items.Split('|'));

    /// <summary>The same by each other way: rows combined, and a table variable written.</summary>
    [Theory]
    [InlineData("SELECT t.c FROM dbo.t AS t UNION ALL SELECT 'none';", " |   |ab|ab |none|xyz")]
    [InlineData("SELECT v.c FROM dbo.t AS t CROSS APPLY (VALUES (t.c), ('none')) AS v (c);", " |   |ab|ab |none|xyz")]
    [InlineData("SELECT v.c FROM (VALUES ('ab '), ('none')) AS v (c);", "ab|ab |none")]
    [InlineData("DECLARE @x TABLE (c varchar(9) NOT NULL); INSERT @x VALUES ('q'); UPDATE x SET c = t.c FROM @x AS x CROSS JOIN dbo.t AS t; SELECT x.c FROM @x AS x;", "q| |   |ab|ab |xyz")]
    [InlineData("DECLARE @x TABLE (c varchar(9) NOT NULL); INSERT @x VALUES ('ab '), ('none'); SELECT x.c FROM @x AS x;", "ab|ab |none")]
    // Stored as long as it is, but cut where the rows are combined.
    [InlineData("DECLARE @x TABLE (c varchar(3) NOT NULL); INSERT @x VALUES ('ab '), ('q        '); SELECT x.c FROM @x AS x;", "ab|ab |q|q  ")]
    [InlineData("DECLARE @x TABLE (c nvarchar(3) NOT NULL); INSERT @x VALUES ('ab '), ('q        '); SELECT x.c FROM @x AS x;", "ab|ab |q|q  ")]
    [InlineData("DECLARE @x TABLE (c varchar(max) NOT NULL); INSERT @x VALUES ('ab '), ('q     '); SELECT x.c FROM @x AS x;", "ab|ab |q|q     ")]
    [InlineData("DECLARE @x TABLE (c nvarchar(3) NOT NULL); INSERT @x VALUES (N'ab '), (N'q        '); SELECT x.c FROM @x AS x;", "ab |q  ")]
    [InlineData("DECLARE @x TABLE (c char(3) NOT NULL); INSERT @x VALUES ('ab '), ('q        '); SELECT x.c FROM @x AS x;", "ab |q  ")]
    public void A_set_that_reaches_a_varchar_by_another_way_holds_each_item_with_and_without_its_padding(string body, string items) =>
        Holds(
            InferProcedure.Infer(
                "dbo.p",
                ("t.sql", "CREATE TABLE dbo.t (c char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz', '')));"),
                ("p.sql", $"CREATE PROCEDURE dbo.p AS {body}")),
            IrValueMatch.Exact,
            items.Split('|'));

    /// <summary>The table a function returns is read by its declaration alone, so it claims no set, though its varchar is cut as any other.</summary>
    [Fact]
    public void A_functions_table_claims_no_set() =>
        Assert.Null(Set(InferProcedure.Infer(
            "dbo.p",
            ("t.sql", "CREATE TABLE dbo.t (c char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (c IN ('ab', 'xyz', '')));"),
            ("f.sql", "CREATE FUNCTION dbo.f() RETURNS @r TABLE (c varchar(9) NOT NULL) AS BEGIN INSERT @r SELECT t.c FROM dbo.t AS t; RETURN; END;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT f.c FROM dbo.f() AS f;"))));

    /// <summary>A char beside another, of any length, is at most its length, since one of the two may be cut; alone, or beside a varchar in an ISNULL, exactly.</summary>
    [Theory]
    [InlineData("CASE WHEN t.id < 4 THEN t.c ELSE CAST('q' AS char(5)) END", false)]
    [InlineData("COALESCE(NULLIF(t.c, 'x'), CAST('q' AS char(5)))", false)]
    [InlineData("ISNULL(CASE WHEN t.id > 4 THEN CAST('q' AS char(5)) END, t.c)", false)]
    [InlineData("ISNULL(CASE WHEN t.id > 4 THEN CAST('q' AS char(5)) END, t.v)", true)]
    [InlineData("CASE WHEN t.id < 4 THEN t.c ELSE CAST('q' AS char(3)) END", false)]
    [InlineData("CASE WHEN t.id < 4 THEN CAST('q' AS char(3)) ELSE t.c END", false)]
    [InlineData("CASE WHEN 1 = 0 THEN CAST('q' AS char(3)) ELSE t.c END", false)]
    [InlineData("COALESCE(CAST(NULL AS char(3)), t.c)", false)]
    [InlineData("ISNULL(CASE WHEN t.id > 4 THEN CAST('q' AS char(3)) END, t.c)", false)]
    [InlineData("GREATEST(CAST('q' AS char(3)), t.c)", false)]
    [InlineData("LEAST(CAST('q' AS char(3)), t.c)", false)]
    [InlineData("CAST(CASE WHEN t.id < 4 THEN CAST('q' AS char(3)) ELSE t.c END AS char(3))", false)]
    [InlineData("CASE WHEN t.id > 0 THEN CASE WHEN t.id < 4 THEN CAST('q' AS char(3)) ELSE t.c END END", false)]
    [InlineData("CASE WHEN t.id < 4 THEN t.c END", true)]
    [InlineData("ISNULL(t.c, CAST('q' AS char(3)))", true)]
    public void A_char_beside_another_is_at_most_its_length(string select, bool isFixed) =>
        Assert.Equal(isFixed, Assert.IsType<IrScalar>(Field(Selected("char(3) NOT NULL", select), "c").Type).Facets?.Length?.IsFixed);
}
