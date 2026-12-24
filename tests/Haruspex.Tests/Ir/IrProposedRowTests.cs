using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The null rule <c>proposed-row</c> (<see cref="IrNullRule.ProposedRow"/>, in provisional 0.49): a value of a row a statement
/// proposed and its table never checked. It labels its document 0.49, and is refused in one labelled before it, as
/// <c>key-unusable</c> is (<see cref="IrKeyUnusableTests"/>). Why:
/// docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md.
/// </summary>
public class IrProposedRowTests
{
    private static string Json() => IrJsonWriter.Write(Document);

    private static readonly IrDocument Document = new(
        new IrSource("tsql"),
        [new IrObject("shop.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
        new Dictionary<string, IrObjectType> { ["PRow"] = new([new IrField("v", new IrScalar(IrScalarKind.Bytes, null, "varbinary(8)"), IrPresence.Always, [new IrNullReason(IrNullRule.ProposedRow, "p.sql:2:8")])]) },
        []);

    [Fact]
    public void Its_text_finishes_may_be_null_because() => Assert.Equal(
        "an INSTEAD OF trigger runs in place of the write, so OUTPUT gives the row proposed, which the table never checked",
        IrReasons.Text(IrNullRule.ProposedRow));

    [Fact]
    public void A_value_with_it_is_written_and_read_back_and_alone_labels_its_document_0_49()
    {
        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", Json(), StringComparison.Ordinal);
        Assert.Contains("\"rule\": \"proposed-row\"", Json(), StringComparison.Ordinal);
        Assert.Equal(Document, IrJsonReader.Read(Json()));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, Json()));
    }

    [Theory]
    [InlineData("0.46")]
    [InlineData("0.48")]
    public void In_a_document_labelled_before_0_49_it_is_refused_by_its_path_and_by_the_schema(string label)
    {
        var json = Json().Replace("\"irVersion\": \"0.49\"", $"\"irVersion\": \"{label}\"", StringComparison.Ordinal);

        Assert.Equal("$.types.PRow.fields[0].nullableBecause[0].rule", Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json)).Path);
        Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }
}
