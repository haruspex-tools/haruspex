using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A document is claimed as JSON only where no value in it may be text that SQL Server writes as it is (decision 0249; observed:
/// <c>RawJsonObservationTests</c>, which runs the same procedures).
/// </summary>
public class RawJsonTests
{
    private static IEnumerable<string> All => RawJson.Forms.Keys.Concat(RawJson.ClrForms.Keys);

    public static TheoryData<string> Raw => [.. All.Where(f => !RawJson.IsKept(f) && !RawJson.IsDocument(f))];

    public static TheoryData<string> Documents => [.. All.Where(RawJson.IsDocument)];

    public static TheoryData<string> Kept => [.. All.Where(RawJson.IsKept)];

    [Theory]
    [MemberData(nameof(Raw))]
    public void A_document_that_may_hold_raw_text_is_not_claimed_as_json(string form)
    {
        var type = Field(RawJson.Infer(form), "v").Type;

        // Stored in a table on one of two paths, it is a string whose JSON isn't known.
        if (form == "branches")
            Assert.Equal("nvarchar(max)", Assert.IsType<IrScalar>(type).Sql);
        else
            Assert.IsType<IrUnknownType>(type);
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void The_results_are_unknown_where_a_statement_s_own_for_json_may_hold_raw_text(string form) =>
        Assert.Null(Assert.Single(RawJson.Infer(form).Objects, o => o.Id.EndsWith(form, StringComparison.Ordinal)).Results);

    [Theory]
    [MemberData(nameof(Kept))]
    public void A_document_whose_values_are_surely_json_or_surely_not_is_json(string form) =>
        Assert.IsType<IrJsonText>(Field(RawJson.Infer(form), "v").Type);

    public static TheoryData<string, string> Mixed
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (kind, choice) in RawJson.MixedKinds)
                data.Add(kind, choice);
            return data;
        }
    }

    /// <summary>The mixed forms whose document isn't known: those of JSON held as text.</summary>
    public static TheoryData<string, string> MixedUnknown
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (kind, choice) in RawJson.MixedKinds.Where(m => m.Kind == "text"))
                data.Add(kind, choice);
            return data;
        }
    }

    /// <summary>The mixed forms of a value of the type <c>json</c>, which other text beside it is converted to.</summary>
    public static TheoryData<string, string> MixedTyped
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (kind, choice) in RawJson.MixedKinds.Where(m => m.Kind is "column" or "given" or "returning"))
                data.Add(kind, choice);
            return data;
        }
    }

    private static IrDocument Advised(string value) => RawJson.InferProcedure("advised", $"CREATE PROCEDURE dbo.advised AS {RawJson.Written(value)}");

    private const string Cause = " may give text that isn't JSON, which SQL Server may write into the document as it is where the JSON beside it is held as text. ";

    private const string Reason = Cause
        + "To write JSON, make every value it may give a JSON object or array, and put json_query around the whole. "
        + "To write a string, make a string of the JSON inside it: CAST(... AS nvarchar(max)) + ''. Its own shape isn't known: ";

    [Theory]
    [MemberData(nameof(MixedUnknown))]
    public void The_unknown_names_the_value_and_says_only_what_holds_for_json_as_text_and_for_the_type_json(string kind, string choice)
    {
        // The_advice_for_a_document_holds_for_json_held_as_text_and_for_the_type_json observes each statement of it.
        var value = RawJson.Beside(kind, choice, "none");
        var unknown = Assert.Single(Advised(value).Unknowns);

        // A long expression is named by its start.
        var shown = Shown(value);
        Assert.StartsWith(shown[..Math.Min(40, shown.Length)], unknown.Detail, StringComparison.Ordinal);
        Assert.Contains(Reason, unknown.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("into the JSON as it is", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MixedTyped))]
    public void A_document_of_text_beside_a_value_of_the_type_json_is_json_and_the_unknown_says_that_other_text_fails(string kind, string choice)
    {
        var doc = Advised(RawJson.Beside(kind, choice, "none"));

        Assert.IsType<IrRef>(Assert.IsType<IrJsonText>(Field(doc, "v").Type).Content);
        var unknown = Assert.Single(doc.Unknowns);
        Assert.Equal(IrUnknownReason.JsonShapeUnknown, unknown.Reason);
        Assert.Contains("converts the text beside it to json, which fails where it isn't JSON (13609)", unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("case")]
    [InlineData("iif")]
    [InlineData("choose")]
    public void A_value_of_the_type_json_cast_to_nvarchar_max_is_a_string_beside_other_text(string choice)
    {
        // The server writes a string in every row (observed with the advice).
        var doc = Advised(RawJson.Beside("cast", choice, "none"));
        var content = Assert.IsType<IrRef>(Assert.IsType<IrJsonText>(Field(doc, "v").Type).Content);

        Assert.Empty(doc.Unknowns);
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Assert.Single(doc.Types[content.Name].Fields).Type).Kind);
    }

    [Fact]
    public void A_value_json_modify_writes_is_cast_inside_json_query_since_it_takes_none_of_the_type_json()
    {
        var value = RawJson.Beside("text", "case", "none");
        var unknown = Assert.Single(RawJson.InferProcedure("advised", $"CREATE PROCEDURE dbo.advised AS SELECT JSON_MODIFY(N'{{}}', '$.a', {value}) AS v {RawJson.Typed}").Unknowns);

        Assert.StartsWith(
            Shown(value) + Cause + "To write JSON, make every value it may give a JSON object or array, and put json_query(CAST(... AS nvarchar(max))) around the whole. ",
            unknown.Detail,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_cast_around_the_whole_is_told_to_make_a_string_inside_it()
    {
        var unknown = Assert.Single(Advised($"CAST({RawJson.Beside("text", "case", "none")} AS nvarchar(max))").Unknowns);

        Assert.StartsWith("CAST(CASE WHEN c.i = 2 THEN '…'", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains(Reason, unknown.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Mixed))]
    public void The_advice_for_json_makes_the_document_one_haruspex_knows(string kind, string choice) =>
        Assert.IsType<IrJsonText>(Field(Advised($"JSON_QUERY({RawJson.Beside(kind, choice, "none", "'[]'")})"), "v").Type);

    [Theory]
    [MemberData(nameof(Mixed))]
    public void The_advice_for_a_string_makes_the_document_one_haruspex_knows(string kind, string choice) =>
        Assert.IsType<IrJsonText>(Field(Advised(RawJson.Beside(kind, choice, "both")), "v").Type);

    [Theory]
    [InlineData("LEN", true)]
    [InlineData("FUNCTION_OF_A_LATER_SERVER", false)]
    public void A_function_haruspex_does_not_know_may_give_json(string function, bool json)
    {
        // Beside a stored column, which is never raw, so the call alone decides. No server has the function, so it is no form.
        var type = Field(RawJson.InferProcedure("later", $"CREATE PROCEDURE dbo.later AS SELECT JSON_OBJECT('a': {function}(c.j)) AS v FROM dbo.crate AS c"), "v").Type;

        Assert.Equal(json, type is IrJsonText);
    }

    [Fact]
    public void A_document_of_a_value_the_server_refuses_says_so_and_not_how_to_write_it_otherwise()
    {
        var unknown = Assert.Single(RawJson.InferProcedure("refused", "CREATE PROCEDURE dbo.refused AS SELECT JSON_OBJECT('a': q.x) AS v FROM (VALUES (1, 2)) AS q(x, x)").Unknowns);

        Assert.Equal(IrUnknownReason.Refused, unknown.Reason);
        Assert.DoesNotContain("may give text", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_temporary_column_computed_on_one_path_and_stored_on_the_other_may_be_written_raw_where_they_meet()
    {
        // The server refuses a second CREATE TABLE of a name in one procedure (2714), so no form reaches this.
        var at = new SourceLocation("a.sql", 1, 1);
        var stored = new TempColumn("e", Value.Unknown(new UnknownShape(IrUnknownReason.UnsupportedExpression, "why", at)), null);
        var computed = stored with { MayBeComputed = true };
        var declared = computed with { Declaration = new DeclaredTable("#b", new SourceSpan("a.sql", 1, 1, 1, 2), [], [], [], []) };

        Assert.True(TempColumn.Join(stored, stored, at, "#b.e").Read.IsNeverRaw);
        Assert.False(TempColumn.Join(stored, computed, at, "#b.e").Read.IsNeverRaw);
        Assert.False(TempColumn.Join(stored, declared, at, "#b.e").Read.IsNeverRaw);
    }
}
