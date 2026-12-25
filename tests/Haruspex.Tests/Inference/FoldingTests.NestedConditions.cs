using System.Globalization;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A CASE, or what is read as one, nested in a condition many times over. Whether the server folds it asks each operand of each condition
/// several questions, so asking them afresh at each level multiplies the work, by two or more. These tests rest on no clock: at this
/// depth such work would never end.
/// </summary>
public partial class FoldingTests
{
    private const int Depth = 60;

    /// <summary>The operand of a form's condition, which holds the same form again.</summary>
    private static string Nested(string form, string innermost) =>
        Enumerable.Range(0, Depth).Aggregate(innermost, (inner, _) => string.Format(CultureInfo.InvariantCulture, form, inner));

    [Theory]
    [InlineData("CASE WHEN {0} = 1 THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN {0} = 1 THEN k.id ELSE k.qty END")]
    [InlineData("CASE WHEN {0} = 1 AND k.id = 2 THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN NOT ({0} <> 1 OR k.id = 2) THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN {0} + 1 = 1 THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN {0} IN (1, 2) THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN {0} BETWEEN 1 AND 2 THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN {0} IS NULL THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN COALESCE({0}, 0) = 1 THEN 1 ELSE 0 END")]
    [InlineData("CASE WHEN NULLIF({0}, 0) = 1 THEN 1 ELSE 0 END")]
    [InlineData("CASE {0} WHEN 1 THEN 1 WHEN 2 THEN 2 ELSE 0 END")]
    [InlineData("IIF({0} = 1, 1, 0)")]
    [InlineData("COALESCE({0}, 0)")]
    public void A_condition_nested_many_times_over_is_typed(string form)
    {
        foreach (var innermost in new[] { "k.qty", "@n", "1", "CAST(NULL AS int)" })
            Assert.Equal("int", KindType(Nested(form, innermost)));
    }

    /// <summary>
    /// A CASE nested in the result that constants pick is a NULL constant where the innermost is, which each level asks of the result it
    /// picks, and again as it asks whether every result is NULL or a literal.
    /// </summary>
    [Fact]
    public void A_picked_result_nested_many_times_over_is_known_to_be_null()
    {
        var picked = Nested("CASE WHEN 1 = 1 THEN {0} ELSE NULL END", "CAST(NULL AS int)");
        Assert.Equal("varchar(3)", KindType($"CASE WHEN {picked} IS NULL THEN CAST('a' AS varchar(3)) ELSE k.kind_name END"));
    }

    /// <summary>
    /// What is worked out of a function's body is for one call's arguments: the server folds the first call's CASE where a NULL is given,
    /// never the second's.
    /// </summary>
    [Fact]
    public void A_function_the_server_inlines_is_read_afresh_for_each_calls_arguments()
    {
        const string Function = """
            CREATE FUNCTION dbo.pick(@x int, @y int) RETURNS int AS BEGIN RETURN CASE WHEN @y = 1 THEN 1 ELSE @x END; END;
            GO

            """;
        static string Read(string y) => $"CASE WHEN dbo.pick(k.id, {y}) = 1 THEN CAST('a' AS varchar(3)) ELSE k.kind_name END";
        static string Expected(string y) => y == "NULL" ? "unknown" : "varchar(11)";

        foreach (var (first, second) in new[] { ("k.qty", "NULL"), ("NULL", "k.qty") })
        {
            var doc = KindProcedure($"{Read(first)} AS u, {Read(second)}", before: Function);
            var fields = doc.Types[Assert.IsType<IrRef>(((IrArray)doc.Objects[0].Results![0].Type).Items).Name].Fields;
            string Sql(string name) => (Assert.Single(fields, f => f.Name == name).Type as IrScalar)?.Sql ?? "unknown";
            Assert.Equal((Expected(first), Expected(second)), (Sql("u"), Sql("v")));
        }
    }
}
