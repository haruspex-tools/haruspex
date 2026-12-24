using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The functions whose result doesn't rest on what their argument holds, over the types haruspex has no scalar model of: json, text,
/// ntext, hierarchyid, sql_variant, geography, geometry and vector. Observed in OpaqueFunctionObservationTests.
/// </summary>
public class OpaqueFunctionTests
{
    private const string Tables = """
        CREATE TYPE dbo.Reading FROM sql_variant NOT NULL;
        GO
        CREATE TYPE dbo.Remark FROM ntext NULL;
        GO
        CREATE TABLE dbo.crate (
            id int NOT NULL PRIMARY KEY, name varchar(20) NOT NULL, c nvarchar(max) NOT NULL,
            j json NOT NULL, tx text NOT NULL, ntx ntext NOT NULL, img image NOT NULL, x xml NOT NULL, h hierarchyid NOT NULL,
            sv sql_variant NOT NULL, g geography NOT NULL, gm geometry NOT NULL, v vector(2) NOT NULL, p dbo.Reading NOT NULL,
            jn json NULL, txn text NULL, hn hierarchyid NULL, svn sql_variant NULL, gn geography NULL, vn vector(2) NULL, pn dbo.Remark NULL);
        """;

    private static IrField Read(string expression, string from = "dbo.crate AS k") =>
        Field(InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {expression} AS r FROM {from};")), "r");

    private static void IsInt(IrField field, params IrNullRule[] rules)
    {
        var scalar = Assert.IsType<IrScalar>(field.Type);
        Assert.Equal((IrFormat.Int32, "int"), (scalar.Format, scalar.Sql));
        Assert.All([scalar.Facets?.Min, scalar.Facets?.Max], bound => Assert.Equal(IrFactSourceKind.Type, bound?.From.Kind));
        Assert.Equal(rules, field.NullableBecause.Select(r => r.Rule).Distinct());
    }

    [Theory]
    [InlineData("k.j")]
    [InlineData("k.tx")]
    [InlineData("k.ntx")]
    [InlineData("k.img")]
    [InlineData("k.x")]
    [InlineData("k.h")]
    [InlineData("k.sv")]
    [InlineData("k.g")]
    [InlineData("k.gm")]
    [InlineData("k.v")]
    [InlineData("k.p")]
    [InlineData("(k.j)")]
    public void Datalength_of_a_type_not_modelled_is_an_int_null_only_when_its_argument_is(string argument) => IsInt(Read($"datalength({argument})"));

    [Theory]
    [InlineData("k.jn")]
    [InlineData("k.txn")]
    [InlineData("k.hn")]
    [InlineData("k.svn")]
    [InlineData("k.gn")]
    [InlineData("k.vn")]
    [InlineData("k.pn")]
    public void Datalength_of_one_that_may_be_null_may_be(string argument) => IsInt(Read($"datalength({argument})"), IrNullRule.NullableColumn);

    [Fact]
    public void Datalength_reads_through_a_derived_table_a_join_and_an_aggregate()
    {
        IsInt(Read("datalength(d.h)", "(SELECT k.sv AS h FROM dbo.crate AS k) AS d"));
        IsInt(Read("datalength(o.j)", "dbo.crate AS k LEFT JOIN dbo.crate AS o ON o.id = k.id + 1"), IrNullRule.UnmatchedRow);
        IsInt(Read("sum(datalength(k.j))", "dbo.crate AS k GROUP BY k.id"), IrNullRule.ArithmeticOverflow);
    }

    [Theory]
    [InlineData("json_object('a': 1)")]
    [InlineData("json_query(k.c)")]
    [InlineData("(SELECT 1 AS a FOR JSON PATH)")]
    [InlineData("dbo.missing(k.id)")]
    [InlineData("CAST(k.c AS json)")]
    [InlineData("CASE WHEN k.id = 1 THEN k.sv ELSE k.sv END")]
    public void Datalength_of_a_value_whose_type_is_not_known_exactly_stays_unknown(string argument) =>
        Assert.IsType<IrUnknownType>(Read($"datalength({argument})").Type);

    [Theory]
    [InlineData("checksum(k.h)")]
    [InlineData("checksum(k.svn)")]
    [InlineData("checksum(k.id, k.hn, k.name)")]
    [InlineData("binary_checksum(k.hn)")]
    [InlineData("binary_checksum(k.sv, k.id)")]
    [InlineData("binary_checksum(k.jn, k.id)")]
    [InlineData("checksum(k.p)")]
    [InlineData("binary_checksum(k.p)")]
    [InlineData("binary_checksum(k.pn, k.id)")]
    [InlineData("binary_checksum(k.tx, k.ntx, k.img, k.x, k.g, k.gm, k.v, NULL, k.id)")]
    public void A_checksum_of_what_the_server_reads_is_an_int_never_null(string call) => IsInt(Read(call));

    [Theory]
    [InlineData("checksum(k.g)")]
    [InlineData("binary_checksum(k.j, k.g, NULL)")]
    [InlineData("binary_checksum(k.id, json_object('a': 1))")]
    public void A_checksum_the_server_refuses_or_of_a_type_not_known_exactly_stays_unknown(string call) =>
        Assert.IsType<IrUnknownType>(Read(call).Type);

    [Theory]
    [InlineData("checksum(k.j)")]
    [InlineData("checksum(k.id, k.tx)")]
    [InlineData("checksum(k.v)")]
    [InlineData("checksum(k.pn)")]
    [InlineData("binary_checksum(k.j)")]
    public void A_procedure_with_a_checksum_surely_refused_is_one_the_server_does_not_create(string call) => IsRefused(call);

    private static void IsRefused(string call)
    {
        var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {call} AS r FROM dbo.crate AS k;"));
        Assert.Null(Assert.Single(doc.Objects).Results);
        Assert.Contains("SQL Server refuses", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    /// <summary>What the key x holds, where a call is given to a constructor and to FOR JSON, which must say the same.</summary>
    private static (string Kind, string Rules) Nested(string call)
    {
        var said = ((string[])[$"json_object('x': {call})", $"(SELECT {call} AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)"]).Select(built =>
        {
            var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {built} AS r FROM dbo.crate AS k;"));
            var content = Assert.IsType<IrRef>(Assert.IsType<IrJsonText>(Field(doc, "r").Type).Content);
            var x = doc.Types[content.Name].Fields.Single(f => f.Name == "x");
            var kind = x.Type switch
            {
                IrRef one => "object of " + string.Join(", ", doc.Types[one.Name].Fields.Select(f => f.Name)),
                IrUnknownType { Reason: IrUnknownReason.JsonShapeUnknown } => "json",
                IrUnion => "union",
                var other => other.GetType().Name,
            };
            return (kind, string.Join(", ", x.NullableBecause.Select(r => r.Rule).Distinct()));
        });
        return Assert.Single(said.Distinct());
    }

    [Theory]
    [InlineData("first_value(k.j) OVER (ORDER BY k.id)", "json", "")]
    [InlineData("last_value(k.jn) OVER (ORDER BY k.id)", "json", "NullableColumn")]
    [InlineData("first_value(k.j) OVER (ORDER BY k.id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING)", "json", "EmptyFrame")]
    [InlineData("lag(k.j) OVER (ORDER BY k.id)", "json", "WindowEdge")]
    [InlineData("lead(k.j, 1, NULL) OVER (ORDER BY k.id)", "json", "WindowEdge")]
    [InlineData("lag(k.j, 0) OVER (ORDER BY k.id)", "json", "")]
    [InlineData("lag(k.j, 1, k.j) OVER (ORDER BY k.id)", "json", "")]
    [InlineData("lag(k.j, 1, k.jn) OVER (ORDER BY k.id)", "json", "NullableColumn")]
    [InlineData("lag(k.j, 1, N'[]') OVER (ORDER BY k.id)", "json", "")]
    [InlineData("lag(k.j, 1, k.name) OVER (ORDER BY k.id)", "json", "")]
    [InlineData("lag(json_object('a': k.j)) OVER (ORDER BY k.id)", "object of a", "WindowEdge")]
    [InlineData("lead(json_object('a': k.j), 1, json_object('a': k.j)) OVER (ORDER BY k.id)", "object of a", "")]
    [InlineData("lead(json_object('a': k.j), 1, k.c) OVER (ORDER BY k.id)", "json", "")]
    public void A_window_function_that_gives_a_value_of_the_type_json_back_nests_as_json(string call, string kind, string rules) =>
        Assert.Equal((kind, rules), Nested(call));

    [Theory]
    [InlineData("lag(json_object('a': 1)) OVER (ORDER BY k.id)")]
    [InlineData("first_value((SELECT 1 AS a FOR JSON PATH)) OVER (ORDER BY k.id)")]
    [InlineData("lag(k.j, 1, k.id) OVER (ORDER BY k.id)")]
    [InlineData("lag(k.j, 1, N'zz') OVER (ORDER BY k.id)")]
    [InlineData("first_value(k.h) OVER (ORDER BY k.id)")]
    public void A_window_over_json_held_as_text_or_one_the_server_refuses_stays_unknown(string call) =>
        Assert.IsType<IrUnknownType>(Read(call).Type);

    [Fact]
    public void Max_of_json_is_refused() => IsRefused("max(k.j) OVER (ORDER BY k.id)");
}
