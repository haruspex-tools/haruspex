using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The unknown reason <c>refused</c> (<see cref="IrUnknownReason.Refused"/>, in provisional 0.49): SQL the database refuses, or may.
/// Written and read back, labelling its document 0.49 alone, wherever it stands, and refused in a document labelled before it.
/// Why: docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md.
/// </summary>
public class IrRefusedTests
{
    private static readonly IrUnknownType Type = new(IrUnknownReason.Refused);

    /// <summary>A document whose one field is of <paramref name="field"/>, or whose results are unknown where it is null.</summary>
    private static IrDocument Document(IrType? field, IrUnknownReason? listed)
    {
        const string At = "p.sql:1:1";
        Dictionary<string, IrObjectType> types = [];
        if (field is not null)
            types["PRow"] = new([new IrField("v", field, IrPresence.Always, [])]);
        return new(
            new IrSource("tsql"),
            [new IrObject("shop.p", "P", IrObjectKind.Procedure, At, [], field is null ? null : [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
            types,
            listed is { } reason ? [new IrUnknown("shop.p", field is null ? "results" : "results[0].v", reason, "shop.v cannot be created.", At)] : []);
    }

    private static IrDocument In(string place) => place switch
    {
        "field" => Document(Type, IrUnknownReason.Refused),
        "nested" => Document(new IrArray(Type), IrUnknownReason.Refused),
        _ => Document(null, IrUnknownReason.Refused),
    };

    [Fact]
    public void Its_text_is_true_of_a_refusal_that_is_not_sure_and_its_way_out_is_never_a_declaration()
    {
        Assert.Equal("refused", IrWireNames.Of(IrUnknownReason.Refused));
        Assert.Equal("the database refuses the SQL it comes from, or may, when that is created or when it runs", IrReasons.Text(IrUnknownReason.Refused));
        Assert.Equal("change the SQL, or the declared compatibility level, as the unknown's detail says", IrWaysOut.SqlChange(IrUnknownReason.Refused));
    }

    [Theory]
    [InlineData("field")]
    [InlineData("nested")]
    [InlineData("results")]
    public void Wherever_it_stands_it_is_written_and_read_back_and_alone_labels_its_document_0_49(string place)
    {
        var document = In(place);

        var json = IrJsonWriter.Write(document);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void Another_reason_leaves_the_document_its_label() =>
        Assert.StartsWith("{\n  \"irVersion\": \"0.46\",\n", IrJsonWriter.Write(Document(null, IrUnknownReason.UnsupportedQuery)), StringComparison.Ordinal);

    [Theory]
    [InlineData("field", "$.types.PRow.fields[0].type.reason")]
    [InlineData("nested", "$.types.PRow.fields[0].type.items.reason")]
    [InlineData("results", "$.unknowns[0].reason")]
    public void In_a_document_labelled_before_0_49_it_is_refused_by_its_path_and_by_the_schema(string place, string path)
    {
        foreach (var label in new[] { "0.46", "0.48" })
        {
            var json = IrJsonWriter.Write(In(place)).Replace("\"irVersion\": \"0.49\"", $"\"irVersion\": \"{label}\"", StringComparison.Ordinal);

            var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

            Assert.Equal(path, e.Path);
            Assert.Equal($"{path} is \"refused\", which a document holds only labelled 0.49, and this one is labelled {label}.", e.Message);
            Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
        }
    }
}
