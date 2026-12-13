using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// CAST and CONVERT of JSON built here. Observed: Converted_json_stays_json_only_as_its_own_type_or_json,
// Json_converted_with_a_style_to_its_own_type_is_json_below_level_130_and_text_from_it and A_conversion_cuts_or_pads_json_as_any_string_and_varchar_replaces_what_its_code_page_lacks.
public partial class JsonTracingTests
{
    private const string LineQuery = "(SELECT l.sku, l.qty FROM sales.order_line AS l WHERE l.order_id = o.order_id FOR JSON PATH)";

    [Theory]
    [InlineData("CAST({0} AS nvarchar(max))")]
    [InlineData("CONVERT(nvarchar(max), {0})")]
    [InlineData("TRY_CAST({0} AS nvarchar(max))")]
    [InlineData("CAST(CAST({0} AS nvarchar(max)) AS nvarchar(max))")]
    [InlineData("CAST({0} AS json)")]
    [InlineData("CAST(CAST({0} AS json) AS json)")]
    [InlineData("CONVERT(json, {0}, 1)")]
    public void Json_converted_to_its_own_type_or_json_nests_as_json(string conversion)
    {
        var doc = Infer($"SELECT o.order_id, {conversion.Replace("{0}", LineQuery, StringComparison.Ordinal)} AS lines FROM sales.[order] AS o FOR JSON PATH;");

        var lines = Field(doc, "lines");
        AssertLines(doc, lines.Type);
        Assert.Equal([IrNullRule.EmptySubquery], Rules(lines));
        Assert.Empty(doc.Unknowns);
    }

    [Theory]
    [InlineData("CAST({0} AS nvarchar(max))")]
    [InlineData("CAST({0} AS json)")]
    public void Json_converted_to_its_own_type_or_json_is_json_text_in_a_rowset(string conversion)
    {
        var doc = Infer($"SELECT {conversion.Replace("{0}", LineQuery, StringComparison.Ordinal)} AS lines FROM sales.[order] AS o;");

        var lines = Field(doc, "lines");
        AssertLines(doc, Assert.IsType<IrJsonText>(lines.Type).Content!);
        Assert.Equal([IrNullRule.EmptySubquery], Rules(lines));
    }

    [Theory]
    [InlineData("CAST(CAST({0} AS json) AS nvarchar(max))", null)]
    [InlineData("CONVERT(nvarchar(max), CAST({0} AS json), 0)", null)]
    [InlineData("CONVERT(nvarchar(max), {0}, 0)", 130)]
    [InlineData("TRY_CONVERT(nvarchar(max), {0}, 1)", 170)]
    public void Json_of_another_type_or_converted_with_a_style_from_level_130_to_nvarchar_max_is_text_holding_it(string conversion, int? level)
    {
        var lines = Field(InferConverted(conversion, level, out var doc), "lines");

        AssertLines(doc, Assert.IsType<IrJsonText>(lines.Type).Content!);
        Assert.Equal([IrNullRule.EmptySubquery], Rules(lines));
    }

    // Json_converted_with_a_style_to_its_own_type_is_json_below_level_130_and_text_from_it: the style is ignored below 130.
    [Theory]
    [InlineData("CONVERT(nvarchar(max), {0}, 0)", 100)]
    [InlineData("CONVERT(nvarchar(max), {0}, 0)", 120)]
    [InlineData("TRY_CONVERT(nvarchar(max), {0}, 1)", 120)]
    public void Json_converted_to_its_own_type_with_a_style_is_still_json_at_a_level_known_to_be_below_130(string conversion, int level)
    {
        var lines = Field(InferConverted(conversion, level, out var doc), "lines");

        AssertLines(doc, lines.Type);
        Assert.Equal([IrNullRule.EmptySubquery], Rules(lines));
    }

    [Theory]
    [InlineData("CONVERT(nvarchar(max), {0}, 0)", "to its own type", "without the style it nests as JSON at every level")]
    [InlineData("TRY_CONVERT(nvarchar(max), {0}, @id)", "to its own type", "without the style it nests as JSON at every level")]
    [InlineData("CONVERT(nvarchar(max), json_query(N'[1]'), 0)", "to what may be its own type", "the scripts don't record the database's level (the config file's compatibilityLevel declares it)")]
    [InlineData("CONVERT(nvarchar(4000), json_query(N'[1]'), 0)", "to what may be its own type", "the scripts don't record the database's level (the config file's compatibilityLevel declares it)")]
    public void Json_converted_with_a_style_to_a_type_it_may_have_is_unknown_where_the_level_is_not_known(string conversion, string target, string ending)
    {
        InferConverted(conversion, null, out var doc);

        var detail = Unknown(doc, "lines").Detail;
        Assert.Contains(target, detail, StringComparison.Ordinal);
        Assert.Contains("compatibility level 130", detail, StringComparison.Ordinal);
        Assert.Contains("the scripts don't record the database's level", detail, StringComparison.Ordinal);
        Assert.EndsWith(ending.TrimEnd('.') + ".", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_of_a_type_not_known_converted_with_a_style_is_text_from_level_130_and_unknown_below()
    {
        const string Conversion = "CONVERT(nvarchar(max), json_query(N'[1]'), 0)";
        Assert.IsType<IrJsonText>(Field(InferConverted(Conversion, 130, out _), "lines").Type);

        InferConverted(Conversion, 120, out var below);
        Assert.Contains("depends on its own type", Unknown(below, "lines").Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(120)]
    [InlineData(170)]
    public void Json_converted_with_a_style_is_json_text_where_only_its_text_is_read_whatever_the_level(int? level)
    {
        // Json_converted_with_a_style_is_the_same_text_at_every_level_where_only_its_text_is_read.
        var styled = $"CONVERT(nvarchar(max), {LineQuery}, 0)";
        var rows = InferAt(level, $"SELECT {styled} AS lines, CONVERT(nvarchar(4000), json_query(N'[1]'), 0) AS short FROM sales.[order] AS o;");
        AssertLines(rows, Assert.IsType<IrJsonText>(Field(rows, "lines").Type).Content!);
        Assert.Equal("nvarchar(4000)", Assert.IsType<IrScalar>(Field(rows, "short").Type).Sql);

        var queried = InferAt(level, $"SELECT json_query({styled}) AS lines FROM sales.[order] AS o FOR JSON PATH;");
        AssertLines(queried, Field(queried, "lines").Type);

        var assigned = InferAt(level, $"DECLARE @lines nvarchar(max); SELECT @lines = {styled} FROM sales.[order] AS o WHERE o.order_id = @id; SELECT json_query(@lines) AS lines FOR JSON PATH;");
        AssertLines(assigned, Field(assigned, "lines").Type);
    }

    [Fact]
    public void Json_converted_with_a_style_in_a_derived_table_is_unknown_where_the_level_is_not_known()
    {
        // Read again by FOR JSON, the derived table's column nests as the level decides.
        var doc = Infer($"SELECT d.lines FROM (SELECT CONVERT(nvarchar(max), {LineQuery}, 0) AS lines FROM sales.[order] AS o) AS d FOR JSON PATH;");

        Assert.Contains("compatibility level 130", Unknown(doc, "lines").Detail, StringComparison.Ordinal);
    }

    /// <summary>The procedure whose FOR JSON column <c>lines</c> is <paramref name="conversion"/> of an order's lines, at a level, or in a folder.</summary>
    private static IrDocument InferConverted(string conversion, int? level, out IrDocument doc) =>
        doc = InferAt(level, $"SELECT o.order_id, {conversion.Replace("{0}", LineQuery, StringComparison.Ordinal)} AS lines FROM sales.[order] AS o FOR JSON PATH;");

    [Theory]
    [InlineData("nvarchar(4000)", "nvarchar(4000)")]
    [InlineData("nvarchar(10)", "nvarchar(10)")]
    [InlineData("varchar(max)", "varchar(max)")]
    [InlineData("varchar(100)", "varchar(100)")]
    [InlineData("nchar(20)", "nchar(20)")]
    [InlineData("nvarchar", "nvarchar(30)")]
    public void Json_converted_to_another_string_type_is_a_string_of_that_type(string target, string sql)
    {
        var doc = Infer($"SELECT o.order_id, CAST({LineQuery} AS {target}) AS lines FROM sales.[order] AS o FOR JSON PATH;");

        var lines = Field(doc, "lines");
        var scalar = Assert.IsType<IrScalar>(lines.Type);
        Assert.Equal(IrScalarKind.String, scalar.Kind);
        Assert.Equal(sql, scalar.Sql);
        Assert.Equal([IrNullRule.EmptySubquery], Rules(lines));
    }

    [Fact]
    public void Json_text_converted_to_json_is_json_again()
    {
        var doc = Infer("SELECT o.order_id, CAST((SELECT o.total FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS json) AS detail FROM sales.[order] AS o FOR JSON PATH;");

        var detail = Field(doc, "detail");
        Assert.Equal(["total"], Names(doc, detail.Type));
        Assert.Empty(doc.Unknowns);
    }

    [Theory]
    // json_query's type follows its argument's: nvarchar(4000) over a shorter string, so whether either cast keeps it JSON is
    // not known here.
    [InlineData("nvarchar(max)")]
    [InlineData("nvarchar(4000)")]
    public void Json_of_a_type_not_known_converted_to_a_type_it_may_have_is_unknown(string target)
    {
        var doc = Infer($$"""SELECT CAST(json_query(N'{"a": 1}') AS {{target}}) AS x FOR JSON PATH;""");

        Assert.Contains("depends on its own type", Unknown(doc, "x").Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_converted_to_a_type_that_is_not_a_string_is_unknown()
    {
        var doc = Infer($"SELECT o.order_id, CAST({LineQuery} AS int) AS lines FROM sales.[order] AS o FOR JSON PATH;");

        Assert.Contains("a conversion of JSON is not modelled yet", Unknown(doc, "lines").Detail, StringComparison.Ordinal);
    }
}
