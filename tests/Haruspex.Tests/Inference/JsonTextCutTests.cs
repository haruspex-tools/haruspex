using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// JSON text converted to a type that may cut it, or to a code page that may change it, is a string of that type and not JSON
/// (observed: <c>JsonTextCutObservationTests</c>, which runs the same procedures).
/// </summary>
public class JsonTextCutTests
{
    public static TheoryData<string> Kept => [.. LongJson.Forms.Keys.Where(f => f.EndsWith("_kept", StringComparison.Ordinal))];

    [Theory]
    [MemberData(nameof(Kept))]
    public void Json_that_arrives_whole_is_json(string form) =>
        Assert.NotNull(Assert.IsType<IrJsonText>(Field(LongJson.Infer(form), "v").Type).Content);

    [Theory]
    [InlineData("json_iif")]
    [InlineData("json_isnull")]
    [InlineData("json_query")]
    [InlineData("json_cast")]
    public void Json_beside_a_json_value_is_json(string form) =>
        Assert.IsType<IrJsonText>(Field(LongJson.Infer(form), "v").Type);

    [Theory]
    [InlineData("query_iif")]
    [InlineData("query_literal")]
    [InlineData("query_isnull")]
    [InlineData("query_derived")]
    [InlineData("query_nested")]
    [InlineData("query_step")]
    [InlineData("query_isnull_iif")]
    [InlineData("query_isnull_values")]
    [InlineData("query_path")]
    [InlineData("query_union")]
    [InlineData("query_parameter_written")]
    public void Json_beside_json_query_s_that_may_cut_it_is_unknown(string form) =>
        Assert.IsType<IrUnknownType>(Field(LongJson.Infer(form), "v").Type);

    [Theory]
    [InlineData("query_folded_inner")]
    [InlineData("query_folded_star")]
    public void A_folded_string_beside_a_query_whose_collation_may_differ_is_unknown(string form) =>
        Assert.IsType<IrUnknownType>(Field(LongJson.Infer(form), "v").Type);

    [Theory]
    [InlineData("query_insert", "nvarchar(max)")]
    [InlineData("parameter_iif", "varchar(100)")]
    [InlineData("parameter_coalesce", "varchar(100)")]
    [InlineData("parameter_choose", "varchar(100)")]
    [InlineData("parameter_union", "varchar(100)")]
    [InlineData("parameter_union_star", "varchar(100)")]
    [InlineData("parameter_values", "varchar(100)")]
    [InlineData("parameter_subquery", "varchar(100)")]
    [InlineData("parameter_derived", "varchar(100)")]
    [InlineData("parameter_isnull", "varchar(100)")]
    [InlineData("parameter_computed", "varchar(100)")]
    [InlineData("parameter_inner_name", "varchar(100)")]
    [InlineData("parameter_inner_alias", "varchar(100)")]
    [InlineData("parameter_inner_star", "varchar(100)")]
    [InlineData("parameter_inner_star_iif", "varchar(100)")]
    [InlineData("parameter_inner_union", "varchar(100)")]
    [InlineData("parameter_inner_isnull", "varchar(100)")]
    [InlineData("parameter_inner_values", "varchar(100)")]
    [InlineData("case_literal", "nvarchar(4000)")]
    [InlineData("case_column", "nvarchar(4000)")]
    [InlineData("iif_column", "nvarchar(4000)")]
    [InlineData("choose_column", "nvarchar(4000)")]
    [InlineData("coalesce_literal", "nvarchar(4000)")]
    [InlineData("coalesce_column", "nvarchar(4000)")]
    [InlineData("values_literal", "nvarchar(4000)")]
    [InlineData("values_column", "nvarchar(4000)")]
    [InlineData("union_literal", "nvarchar(4000)")]
    [InlineData("union_column", "nvarchar(4000)")]
    [InlineData("union_step", "nvarchar(max)")]
    [InlineData("insert_column", "nvarchar(max)")]
    [InlineData("insert_temporary", "nvarchar(max)")]
    [InlineData("nested", "nvarchar(4000)")]
    [InlineData("nested_isnull", "nvarchar(4000)")]
    [InlineData("derived", "nvarchar(4000)")]
    [InlineData("folded", "nvarchar(4000)")]
    [InlineData("stored", "nvarchar(4000)")]
    [InlineData("isnull_literal", "nvarchar(4000)")]
    [InlineData("isnull_national_literal", "nvarchar(4000)")]
    [InlineData("isnull_column", "varchar(100)")]
    [InlineData("isnull_coalesce_ends_bare", "varchar(200)")]
    [InlineData("isnull_quote_literal", "varchar(100)")]
    [InlineData("isnull_quote_column", "varchar(100)")]
    [InlineData("isnull_utf8", "varchar(100)")]
    [InlineData("coalesce_plain", "nvarchar(4000)")]
    [InlineData("isnull_plain", "varchar(100)")]
    public void Json_that_may_be_cut_or_changed_is_a_string_of_the_expression_s_type(string form, string type)
    {
        var doc = LongJson.Infer(form);

        Assert.Empty(doc.Unknowns);
        Assert.Equal(type, Assert.IsType<IrScalar>(Field(doc, "v").Type).Sql);
    }
}
