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

    [Fact]
    public void The_unknown_names_the_value_and_says_how_to_write_a_string_or_json()
    {
        var unknown = Assert.Single(RawJson.Infer("case").Unknowns);

        Assert.StartsWith("CASE WHEN c.i = 1 THEN 'abc' ELSE JSON_QUERY(c.j) END may give text that SQL Server writes into the JSON as it is", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("add + ''", unknown.Detail, StringComparison.Ordinal);
        Assert.Contains("A cast to nvarchar(max) isn't enough", unknown.Detail, StringComparison.Ordinal);
    }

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
