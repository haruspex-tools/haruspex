using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A literal is its own value, a one-item set, and an expression that returns one of its operands' values carries their sets,
/// each converted to the expression's type as the server converts it (decision 0229). The server's values for each form are
/// checked in the differential tests' <c>LiteralValueSetObservationTests</c>, under a case-sensitive and a case-insensitive
/// collation.
/// </summary>
public class LiteralValueSetTests
{
    private const string Tables = """
        CREATE TABLE dbo.t (
            id int NOT NULL PRIMARY KEY, n int NULL, short varchar(3) NULL, code char(4) NULL, label varchar(8) NOT NULL,
            status varchar(10) NULL CONSTRAINT ck_status CHECK (status IN ('open', 'shut')));
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    private static EquatableArray<IrField> Fields(IrDocument doc, IrType type) => doc.Types[Assert.IsType<IrRef>(type).Name].Fields;

    /// <summary>The field <paramref name="name"/> of the last result's row, a rowset's or FOR JSON's.</summary>
    private static IrField Field(IrDocument doc, string name)
    {
        var results = doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail)));
        return Assert.Single(Fields(doc, ((IrArray)results[^1].Type).Items), f => f.Name == name);
    }

    /// <summary>The field's value set as <c>match: a|b</c>, items in the IR's order, or null when it has none.</summary>
    private static string? Set(IrDocument doc, string name) => Set(Field(doc, name).Type);

    private static string? Set(IrType type) => type is IrScalar { Facets.Values: { } set }
        ? $"{IrWireNames.Of(set.Match)}: {string.Join("|", set.Items.Select(i => i.Text))}"
        : null;

    // ---- a literal on its own ---------------------------------------------------------------------------------------

    [Fact]
    public void A_literal_is_its_own_value()
    {
        // As written, trailing spaces kept and the empty string included; a negative number with its sign, written next to it or
        // outside parentheses; an integer past int's range is numeric and still its value.
        var doc = Procedure("""
            SELECT 'order' AS kind, N'order' AS wide, 'a  ' AS spaced, '' AS empty, 1 AS version, 2.50 AS price,
                   -5 AS neg, -2.5 AS negative_decimal, -(2.5) AS negative_bracketed, +7 AS pos, 9999999999 AS big, -9999999999 AS negative_big
            FROM dbo.t;
            """);
        Assert.Equal("exact: order", Set(doc, "kind"));
        Assert.Equal("exact: order", Set(doc, "wide"));
        Assert.Equal("exact: a  ", Set(doc, "spaced"));
        Assert.Equal("exact: ", Set(doc, "empty"));
        Assert.Equal("exact: 1", Set(doc, "version"));
        Assert.Equal("exact: 2.5", Set(doc, "price"));
        Assert.Equal("exact: -5", Set(doc, "neg"));
        Assert.Equal("exact: -2.5", Set(doc, "negative_decimal"));
        Assert.Equal("exact: -2.5", Set(doc, "negative_bracketed"));
        Assert.Equal("exact: 7", Set(doc, "pos"));
        Assert.Equal("exact: 9999999999", Set(doc, "big"));
        Assert.Equal("exact: -9999999999", Set(doc, "negative_big"));

        var from = ((IrScalar)Field(doc, "kind").Type).Facets!.Values!.From;
        Assert.Equal(IrFactSourceKind.Expression, Assert.Single(from).Kind);
    }

    [Fact]
    public void A_literal_changed_by_an_expression_has_no_set()
    {
        // Each of these returns another value: a conversion pads, cuts or retypes, a function changes it, a float or money literal
        // claims none. A conversion to its own type changes nothing, so the set holds.
        var doc = Procedure("""
            SELECT CAST('ab' AS char(5)) AS padded, CAST('order' AS varchar(3)) AS cut, CAST(1 AS bigint) AS wider,
                   CAST('ab' AS varchar(2)) AS same, UPPER('x') AS upper, RTRIM('a  ') AS trimmed, 'x' + label AS joined,
                   -(n) AS negated, 1e0 AS float, $1 AS money
            FROM dbo.t;
            """);
        foreach (var name in (string[])["padded", "cut", "wider", "upper", "trimmed", "joined", "negated", "float", "money"])
            Assert.True(Set(doc, name) is null, $"{name} has the set {Set(doc, name)}");
        Assert.Equal("exact: ab", Set(doc, "same"));
    }

    [Fact]
    public void A_literal_keeps_its_set_through_a_derived_table_and_json()
    {
        // A derived table's column, a json_object value and a FOR JSON column are the value as it is.
        var derived = Procedure("SELECT d.kind FROM (SELECT 'order' AS kind) AS d;");
        Assert.Equal("exact: order", Set(derived, "kind"));

        var json = Procedure("SELECT 'order' AS kind, 1 AS v, t.id FROM dbo.t AS t FOR JSON PATH;");
        Assert.Equal("exact: order", Set(json, "kind"));
        Assert.Equal("exact: 1", Set(json, "v"));
    }

    // ---- CASE, COALESCE and ISNULL ----------------------------------------------------------------------------------

    [Fact]
    public void Coalesce_joins_its_arguments_sets()
    {
        // The form that lost its set before: a bare literal as the fallback keeps the CASE's set beside its own. A NULL adds nothing; a varchar result
        // doesn't pad a literal beside a char (observed: case_char, coalesce_char). An argument with no set leaves none.
        var doc = Procedure("""
            SELECT COALESCE(CASE WHEN n > 0 THEN 'a' END, 'order') AS fallback,
                   COALESCE(NULL, CASE WHEN n > 0 THEN 'x' END, 'y') AS with_null,
                   COALESCE(CASE WHEN n > 0 THEN 1 END, 2.5) AS number,
                   COALESCE(short, 'none') AS open_column
            FROM dbo.t;
            """);
        Assert.Equal("exact: a|order", Set(doc, "fallback"));
        Assert.Equal("exact: x|y", Set(doc, "with_null"));
        Assert.Equal("exact: 1|2.5", Set(doc, "number"));
        Assert.Null(Set(doc, "open_column"));
    }

    [Fact]
    public void Case_joins_its_results_sets_a_columns_check_set_included()
    {
        // As a set operation does: every result's set, converted; sets of different matches are not merged.
        var doc = Procedure("""
            SELECT CASE WHEN n > 0 THEN status ELSE status END AS checked,
                   CASE WHEN n > 0 THEN status ELSE 'none' END AS mixed,
                   IIF(n > 0, -1, 2.5) AS number
            FROM dbo.t;
            """);
        Assert.Equal("collation: open|shut", Set(doc, "checked"));
        Assert.Null(Set(doc, "mixed"));
        Assert.Equal("exact: -1|2.5", Set(doc, "number"));
    }

    [Fact]
    public void Isnull_converts_the_seconds_set_to_the_firsts_type()
    {
        // ISNULL is its first argument's type, so the second is cut short and padded to a fixed length (observed: isnull_short,
        // isnull_char); a number rounded or truncated into it (isnull_dec, isnull_int_dec). The table variable's second row
        // makes each column nullable, so the second argument may be the value.
        var doc = Procedure("""
            DECLARE @c TABLE (k int NOT NULL, c char(4) NULL, d decimal(3,1) NULL, i int NULL);
            INSERT @c (k, c, d, i) VALUES (1, 'pq', 1.5, 7), (2, NULL, NULL, NULL);
            SELECT ISNULL(CASE WHEN x.k > 1 THEN 'abc' END, 'order') AS cut,
                   ISNULL(x.c, 'ab') AS padded,
                   ISNULL(x.d, 2.25) AS rounded,
                   ISNULL(x.i, 2.7) AS truncated,
                   ISNULL(x.i, 'a') AS string_into_int
            FROM @c AS x;
            """);
        Assert.Equal("exact: abc|ord", Set(doc, "cut"));
        Assert.Equal("exact: ab  |pq  ", Set(doc, "padded"));
        Assert.Equal("exact: 1.5|2.3", Set(doc, "rounded"));
        Assert.Equal("exact: 2|7", Set(doc, "truncated"));
        Assert.Null(Set(doc, "string_into_int"));
    }

    [Fact]
    public void Isnull_gives_no_set_where_the_conversion_changes_a_value_it_does_not_model()
    {
        // A number into a string is '*' when too long, or fails (observed: isnull_vc_int); a number into a bit is 1 for any value
        // but 0 (isnull_bit); a character beyond ASCII into a varchar of another code page becomes another (isnull_greek,
        // isnull_utf8); an item outside the type overflows, which is no value, and an empty set is no claim.
        var doc = Procedure("""
            DECLARE @c TABLE (k int NOT NULL, v varchar(1) NULL, b bit NULL, g varchar(5) NULL, t tinyint NULL);
            INSERT @c (k, v, b, g, t) VALUES (1, 'k', 1, 'm', 7), (2, NULL, NULL, NULL, NULL);
            SELECT ISNULL(x.v, 10) AS number_into_string, ISNULL(x.b, 2) AS into_bit, ISNULL(x.g, N'é') AS code_page,
                   ISNULL(x.t, 300) AS overflow
            FROM @c AS x;
            """);
        Assert.Null(Set(doc, "number_into_string"));
        Assert.Null(Set(doc, "into_bit"));
        Assert.Null(Set(doc, "code_page"));
        Assert.Equal("exact: 7", Set(doc, "overflow"));
    }

    // ---- set operations, VALUES and stored values -------------------------------------------------------------------

    [Fact]
    public void A_set_operation_and_values_convert_each_literal_by_its_value()
    {
        // 10 beside 2.5 is numeric(3,1), which holds 10: converted by its value, not its type (int, which numeric(3,1) doesn't hold).
        var union = Procedure("SELECT 10 AS v UNION ALL SELECT 2.5;");
        Assert.Equal("exact: 2.5|10", Set(union, "v"));

        var values = Procedure("SELECT x.v, x.k FROM (VALUES (10, 'a'), (2.5, 'bb'), (3, 'c  ')) AS x (v, k);");
        Assert.Equal("exact: 2.5|3|10", Set(values, "v"));
        Assert.Equal("exact: a|bb|c  ", Set(values, "k"));

        var labels = Procedure("SELECT x.k FROM (VALUES ('a'), (N'b')) AS x (k);");
        Assert.Equal("exact: a|b", Set(labels, "k"));
    }

    [Fact]
    public void Select_into_a_temporary_table_holds_each_item_with_and_without_its_trailing_spaces()
    {
        // Under the caller's ANSI_PADDING off, a temporary table's varchar may lose a value's trailing spaces (a CASE's 'c  ' is
        // stored as c), and never gains any: an item that ends in a space may be stored without it, and a set none of whose items
        // does is unchanged.
        var doc = Procedure("""
            SELECT CASE WHEN o.n > 0 THEN 'debtor' WHEN o.n < 0 THEN 'credit' ELSE 'settled' END AS position,
                   CASE WHEN o.n > 0 THEN 'a ' ELSE 'b' END AS spaced
            INTO #t FROM dbo.t AS o;
            SELECT x.position, x.spaced FROM #t AS x;
            """);
        Assert.Equal("exact: credit|debtor|settled", Set(doc, "position"));
        Assert.Equal("exact: a|a |b", Set(doc, "spaced"));
    }

    [Fact]
    public void Select_into_a_nullable_char_holds_each_item_with_and_without_its_padding()
    {
        // COALESCE of two char(4) is a char(4) the server makes nullable, so made under ANSI_PADDING off it is stored without its
        // padding.
        var doc = Procedure("""
            DECLARE @s TABLE (c char(4) NULL, d char(4) NULL);
            INSERT @s (c, d) VALUES ('ab', 'xy');
            SELECT COALESCE(s.c, s.d) AS c INTO #t FROM @s AS s;
            SELECT x.c FROM #t AS x;
            """);
        Assert.Equal("exact: ab|ab  |xy|xy  ", Set(doc, "c"));
    }

    [Fact]
    public void A_variable_assigned_a_literal_has_no_set()
    {
        // A variable keeps its declared type's facts for every value it is assigned (a follow-up may carry sets there).
        var doc = Procedure("""
            DECLARE @k varchar(10) = 'order';
            SELECT @k AS k;
            """);
        Assert.Null(Set(doc, "k"));
    }

    // ---- where a set doesn't survive a conversion -------------------------------------------------------------------

    [Fact]
    public void A_set_a_check_gives_does_not_hold_in_a_shorter_column()
    {
        // A CHECK compares under the column's collation, so its set names no exact value to cut (observed:
        // A_value_a_check_lists_is_cut_short_in_a_shorter_column_under_ansi_warnings_off).
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("o.sql", "CREATE TABLE dbo.o (kind nvarchar(20) NOT NULL CHECK (kind IN (N'retail', N'trade')));"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS CREATE TABLE #t (k nvarchar(3) NOT NULL); INSERT #t (k) SELECT o.kind FROM dbo.o AS o; SELECT t.k FROM #t AS t;"));

        Assert.Null(Set(doc, "k"));
    }

    [Fact]
    public void A_set_with_a_surrogate_pair_does_not_hold_where_a_shorter_type_may_split_it()
    {
        // Observed: isnull_pair, in LiteralValueSetObservationTests, which gives the first half of the pair alone.
        var doc = Procedure("SELECT ISNULL(IIF(x.n = 1, N'x', NULL), IIF(x.id = 1, N'😀', N'b')) AS v FROM dbo.t AS x;");

        Assert.Null(Set(doc, "v"));
    }
}
