using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The null rule <c>key-unusable</c> (<see cref="IrNullRule.KeyUnusable"/>, in provisional 0.49): a value encrypted, decrypted or
/// signed with a key that may not be usable. Written and read back, labelling its document 0.49 alone, and refused in a document
/// labelled before it. Why: docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md.
/// </summary>
public class IrKeyUnusableTests
{
    private static IrDocument Document(params IrNullReason[] because) => new(
        new IrSource("tsql"),
        [new IrObject("shop.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [],
            [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
        new Dictionary<string, IrObjectType> { ["PRow"] = new([new IrField("v", new IrScalar(IrScalarKind.Bytes, null, "varbinary(8000)"), IrPresence.Always, [.. because])]) },
        []);

    private static readonly IrNullReason Unusable = new(IrNullRule.KeyUnusable, "p.sql:2:8") { Detail = "NULL when the key isn't open in the session" };

    [Fact]
    public void Its_name_is_key_unusable_and_its_text_finishes_may_be_null_because()
    {
        Assert.Equal("key-unusable", IrWireNames.Of(IrNullRule.KeyUnusable));
        Assert.Equal(
            "it encrypts, decrypts or signs with a key that may not be usable: not open in the session, or not the key, passphrase, password or authenticator its bytes need",
            IrReasons.Text(IrNullRule.KeyUnusable));
        var document = Document(Unusable);
        Assert.Empty(IrWaysOut.Of(document, "PRow", document.Types["PRow"].Fields[0]));
    }

    [Fact]
    public void A_value_with_it_is_written_and_read_back_and_alone_labels_its_document_0_49()
    {
        var document = Document(Unusable);

        var json = IrJsonWriter.Write(document);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Contains("\"rule\": \"key-unusable\"", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void Without_it_the_document_keeps_its_label() =>
        Assert.StartsWith(
            "{\n  \"irVersion\": \"0.46\",\n",
            IrJsonWriter.Write(Document(new IrNullReason(IrNullRule.OutOfRange, "p.sql:2:8"))),
            StringComparison.Ordinal);

    [Fact]
    public void A_reason_of_it_in_a_document_labelled_before_0_49_is_refused_by_its_path()
    {
        var json = IrJsonWriter.Write(Document(new IrNullReason(IrNullRule.OutOfRange, "p.sql:2:8"), Unusable))
            .Replace("\"irVersion\": \"0.49\"", "\"irVersion\": \"0.48\"", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.Equal("$.types.PRow.fields[0].nullableBecause[1].rule", e.Path);
        Assert.Equal(
            "$.types.PRow.fields[0].nullableBecause[1].rule is \"key-unusable\", which a document holds only labelled 0.49, and this one is labelled 0.48.",
            e.Message);
    }

    [Theory]
    [InlineData("0.46")]
    [InlineData("0.48")]
    public void The_schema_refuses_a_reason_of_it_in_a_document_labelled_before_0_49(string label)
    {
        var json = IrJsonWriter.Write(Document(Unusable))
            .Replace("\"irVersion\": \"0.49\"", $"\"irVersion\": \"{label}\"", StringComparison.Ordinal);

        Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    /// <summary>A combined document in which the candidate's side alone has the reason: its key is left out when null, and the baseline lacks it.</summary>
    private static IrDocument InASide(IrNullRule rule)
    {
        var document = Document();
        var row = document.Types["PRow"];
        return document with
        {
            Source = document.Source with { Baseline = new IrSource("tsql") },
            Types = new Dictionary<string, IrObjectType>
            {
                ["PRow"] = row with
                {
                    Fields =
                    [
                        row.Fields[0] with
                        {
                            Presence = IrPresence.Optional,
                            Sides = new IrCandidateOnly(new IrFieldSide(IrPresence.OmittedWhenNull, [new IrNullReason(rule, "p.sql:2:8")], "varbinary(8000)")),
                        },
                    ],
                }
            },
        };
    }

    [Fact]
    public void In_a_field_s_side_alone_it_labels_its_document_0_49_too()
    {
        var document = InASide(IrNullRule.KeyUnusable);

        var json = IrJsonWriter.Write(document);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void In_a_side_of_a_document_labelled_before_0_49_it_is_refused_by_its_path()
    {
        var json = IrJsonWriter.Write(InASide(IrNullRule.KeyUnusable)).Replace("\"irVersion\": \"0.49\"", "\"irVersion\": \"0.46\"", StringComparison.Ordinal);

        Assert.Equal("$.types.PRow.fields[0].sides.candidate.nullableBecause[0].rule", Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json)).Path);
    }

    /// <summary>What only a parameter is given (<see cref="IrNullRule.NullAccepted"/>) is refused in a side, as it is in a field.</summary>
    [Fact]
    public void A_side_s_reason_that_only_a_parameter_is_given_is_refused_by_its_path()
    {
        var json = IrJsonWriter.Write(InASide(IrNullRule.NullAccepted));

        Assert.Equal("$.types.PRow.fields[0].sides.candidate.nullableBecause[0].rule", Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json)).Path);
    }
}
