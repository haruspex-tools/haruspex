using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a table type's column of JSON text (0.49), a json or vector column: the round trip, the
/// label held to it, and a column that is neither a scalar nor JSON text. Why:
/// docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The whole sample with its column <c>note</c> a nullable vector(2) column, and its row's field the same.</summary>
    private static IrDocument WithVectorColumn()
    {
        var vector = new IrJsonText(new IrArray(new IrScalar(IrScalarKind.Number, null, "real")) { MinItems = 2, MaxItems = 2 });
        var tableType = IrSamples.Whole.TableTypes["sales.line_list"];
        var row = IrSamples.Whole.Types["LineListRow"];

        return IrSamples.Whole with
        {
            TableTypes = IrSamples.Whole.TableTypes.SetItem(
                "sales.line_list",
                tableType with { Columns = [.. tableType.Columns.Select(c => c.Name != "note" ? c : c with { Sql = "vector(2)", Type = vector, Collation = null })] }),
            Types = new Dictionary<string, IrObjectType>(IrSamples.Whole.Types)
            {
                ["LineListRow"] = row with { Fields = [.. row.Fields.Select(f => f.Name != "note" ? f : f with { Type = vector })] },
            },
        };
    }

    [Fact]
    public void A_json_text_column_reads_back_equal_under_the_label_0_49()
    {
        var document = WithVectorColumn();
        var json = IrJsonWriter.Write(document);

        Assert.Equal("0.49", document.Version);
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_json_text_column_in_a_document_labelled_before_0_49_is_refused_where_it_is_given()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(WithVectorColumn()))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = IrSamples.Whole.Version;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.tableTypes[\"sales.line_list\"].columns[1].type", e.Path);
    }

    [Fact]
    public void A_table_type_s_column_that_is_neither_a_scalar_nor_json_text_is_refused()
    {
        var e = RefusedWhole(json => json["tableTypes"]!["sales.line_list"]!["columns"]![0]!["type"] = JsonNode.Parse("""{ "kind": "array", "items": { "kind": "number" } }"""));

        Assert.Equal("$.tableTypes[\"sales.line_list\"].columns[0].type", e.Path);
    }
}
