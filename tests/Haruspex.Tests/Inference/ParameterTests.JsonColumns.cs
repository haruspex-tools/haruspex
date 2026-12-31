using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A table type's <c>json</c> and <c>vector(n)</c> columns: JSON text, as a parameter of the type is, in the type's definition and in
/// the row a client sends. The server parses each row's text as it parses such a parameter, refusing one with that parameter's error
/// then 8061 (<c>TableTypeJsonObservationTests</c>). Why: docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public partial class ParameterTests
{
    private const string ProbeList = """
        CREATE TYPE shop.probe_list AS TABLE (
            probe_id int NOT NULL,
            attributes json NULL,
            settings json NOT NULL,
            embedding vector(3) NOT NULL,
            hint vector(2) NULL
        );
        """;

    private static IrDocument Probes(string types) =>
        WithTypes("CREATE PROCEDURE shop.p @probes shop.probe_list READONLY AS SELECT 1 AS one;", types);

    [Fact]
    public void A_json_column_is_json_text_of_any_json_and_null_only_where_the_column_may_be()
    {
        var document = Probes(ProbeList);
        var row = RowOf(document, Assert.Single(document.Objects[0].Parameters));
        var definition = document.TableTypes["shop.probe_list"];

        // What it holds isn't said: as a json parameter, its text is any JSON the server takes.
        Assert.Equal([new IrJsonText(), new IrJsonText()], [definition.Columns[1].Type, definition.Columns[2].Type]);
        Assert.Equal([new IrJsonText(), new IrJsonText()], [row.Fields[1].Type, row.Fields[2].Type]);
        Assert.Equal([true, false], [row.Fields[1].Nullable, row.Fields[2].Nullable]);
        Assert.Equal(IrNullRule.NullableColumn, Assert.Single(row.Fields[1].NullableBecause).Rule);
        Assert.Empty(document.Unknowns);
    }

    [Fact]
    public void A_vector_column_is_the_json_text_a_vector_parameter_of_its_dimensions_is()
    {
        // The parameter's type, range and all (decision 0188): the server parses a row's text as it parses the parameter's.
        var document = WithTypes(
            "CREATE PROCEDURE shop.p @probes shop.probe_list READONLY, @near vector(3), @hint vector(2) AS SELECT 1 AS one;",
            ProbeList);
        var parameters = document.Objects[0].Parameters;
        var row = RowOf(document, parameters[0]);
        var definition = document.TableTypes["shop.probe_list"];

        Assert.Equal(parameters[1].Type, definition.Columns[3].Type);
        Assert.Equal(parameters[2].Type, definition.Columns[4].Type);
        Assert.Equal([parameters[1].Type, parameters[2].Type], [row.Fields[3].Type, row.Fields[4].Type]);
        var items = Assert.IsType<IrScalar>(Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(row.Fields[3].Type).Content).Items);
        Assert.Equal(("-340282356779733623858607532500980858880", "340282356779733623858607532500980858880"), (items.Facets?.Min?.Value, items.Facets?.Max?.Value));
        Assert.Equal([false, true], [row.Fields[3].Nullable, row.Fields[4].Nullable]);
        Assert.Equal(["json", "json", "vector(3)", "vector(2)"], definition.Columns.Skip(1).Select(c => c.Sql));
    }

    [Fact]
    public void A_document_with_a_json_text_column_is_labelled_0_49() => Assert.Equal(IrDocument.CurrentVersion, Probes(ProbeList).Version);

    [Theory]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, hint vector(3, float16) NULL);",
        "its column hint, of the type vector(3,float16), whose base type SQL Server refuses in a table type (195) unless its preview features are on")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, hint vector(1999) NULL);",
        "its column hint, of the type vector(1999), whose dimensions SQL Server refuses (2717 past 1998), so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, hint vector(0) NULL);",
        "its column hint, of the type vector(0), whose dimensions SQL Server refuses (1001 for none), so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, hint vector(3, float64) NULL);",
        "its column hint, of the type vector(3,float64), whose base type SQL Server doesn't know (195), so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.doc FROM json;\nGO\nCREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, d shop.doc NULL);",
        "its column d, of the alias type shop.doc of json, which SQL Server refuses to create (error 222 on SQL Server 2022, 13657 on 2025), so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.near FROM vector(3);\nGO\nCREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, v shop.near NULL);",
        "its column v, of the alias type shop.near of vector(3), which SQL Server refuses to create (error 102 or 222 on SQL Server 2022, 42212 on 2025), so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.near FROM vector(3, float16);\nGO\nCREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, v shop.near NULL);",
        "its column v, of the alias type shop.near of vector(3,float16), which SQL Server refuses to create, so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.near FROM vector(1999);\nGO\nCREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, v shop.near NULL);",
        "its column v, of the alias type shop.near of vector(1999), which SQL Server refuses to create, so no database holds it")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int NOT NULL, j json NULL, n AS (JSON_VALUE(j, '$.n')));",
        "a computed column, n, so no row can be sent in it (error 271, even for none)")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (probe_id int IDENTITY NOT NULL, v vector(3) NULL);",
        "an identity column, probe_id, so no row can be sent in it (error 1077, even for none)")]
    [InlineData(
        "CREATE TYPE shop.probe_list AS TABLE (stamp rowversion, j json NULL);",
        "a rowversion column, stamp, so no row can be sent in it (error 273, even for none)")]
    public void A_table_type_whose_json_or_vector_rows_can_t_be_sent_or_held_stays_unknown_saying_why(string types, string why)
    {
        var document = Probes(types);

        Assert.IsType<IrUnknownType>(Assert.Single(document.Objects[0].Parameters).Type);
        Assert.Contains(why, Assert.Single(document.Unknowns).Detail, StringComparison.Ordinal);
    }
}
