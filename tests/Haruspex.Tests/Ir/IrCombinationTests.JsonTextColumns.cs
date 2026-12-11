using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A table type's json or vector column combined as a parameter of its type is: kept where both procedures' columns take the same
/// JSON text, narrowed where one became NOT NULL, and reported where no value is sent to both. Why:
/// docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public partial class IrCombinationTests
{
    private const string JsonLines = "CREATE TYPE shop.lines AS TABLE (id int NOT NULL, attrs json NULL, embedding vector(3) NULL);";

    [Fact]
    public void An_unchanged_json_or_vector_column_combines_as_it_is()
    {
        var document = Taking(JsonLines);

        var combined = Combine(document, document);

        Assert.Empty(combined.Findings);
        Assert.Equal(document.TableTypes, combined.Document.TableTypes);
        Assert.Equal(Row(document), Row(combined.Document));
        Assert.IsType<IrJsonText>(combined.Document.TableTypes["shop.lines"].Columns[2].Type);
    }

    [Fact]
    public void A_vector_column_that_became_NOT_NULL_narrows_to_it()
    {
        var baseline = Taking(JsonLines);
        var candidate = Taking(Edit(JsonLines, "vector(3) NULL", "vector(3) NOT NULL"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal([false, true, false], Row(combined.Document).Fields.Select(f => f.Nullable));
        Assert.Equal(Row(candidate).Fields[2].Type, Row(combined.Document).Fields[2].Type);
        FitsBoth(combined, baseline, candidate);
    }

    [Theory]
    [InlineData("vector(3)", "vector(4)", "from vector(3) to vector(4)")]
    [InlineData("attrs json", "attrs nvarchar(max)", "from json to nvarchar(max)")]
    public void A_json_or_vector_column_changed_as_no_parameter_could_be_bridged_isn_t_either(string from, string to, string what)
    {
        var combined = Combine(Taking(JsonLines), Taking(Edit(JsonLines, from, to)));

        var finding = Assert.Single(combined.Findings);
        Assert.Equal(IrCombinationKind.Unbridgeable, finding.Kind);
        Assert.Contains(what, finding.What, StringComparison.Ordinal);
        Assert.Empty(combined.Document.Objects);
    }
}
