using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a parameter's inferred content, and of why a parameter's isn't inferred (0.49): the round
/// trip, neither beside a declared content or the other, and the label held to them both ways, as decisions 0024 and 0162 label by
/// content. Why: docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The 0.49 sample written, then changed by <paramref name="change"/>, then read.</summary>
    private static IrFormatException RefusedInferred(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Inferred))!.AsObject(); // Never null: the writer writes an object.
        change(json);
        return Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
    }

    [Fact]
    public void Inferred_content_reads_back_equal_under_the_label_0_49()
    {
        var json = IrJsonWriter.Write(IrSamples.Inferred);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Equal(IrSamples.Inferred, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void Either_alone_labels_a_document_0_49()
    {
        var lines = IrSamples.Inferred.Objects.Single(o => o.Id == "sales.get_order").Parameters.Single(p => p.Name == "@items");
        var notes = IrSamples.Inferred.Objects.Single(o => o.Id == "sales.get_order").Parameters.Single(p => p.Name == "@notes");

        Assert.Equal("0.49", With(lines with { ContentNotInferred = null }).Version);
        Assert.Equal("0.49", With(notes).Version);
        Assert.Equal("0.46", IrSamples.NullDefault.Version);

        static IrDocument With(IrParameter parameter) => IrSamples.NullDefault with
        {
            Objects = [.. IrSamples.NullDefault.Objects.Select(o => o.Id != "sales.get_order" ? o : o with { Parameters = [.. o.Parameters, parameter] })],
            Types = new Dictionary<string, IrObjectType>(IrSamples.NullDefault.Types) { ["GetOrderItemsJson"] = IrSamples.Inferred.Types["GetOrderItemsJson"] },
        };
    }

    [Theory]
    [InlineData("0.46")]
    [InlineData("0.47")]
    [InlineData("0.48")]
    public void Inferred_content_in_a_document_labelled_before_0_49_is_refused_where_it_is_given(string label)
    {
        string? at = null;
        var e = RefusedInferred(json =>
        {
            json["irVersion"] = label;
            at = GetOrderParameter(json, "@items").Path + ".inferredContent";
        });

        Assert.Equal(at, e.Path);
        Assert.Equal($"{at} is given, which a document holds only labelled 0.49, and this one is labelled {label}.", e.Message);
    }

    [Fact]
    public void A_document_labelled_0_49_that_holds_none_is_refused_at_its_label()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.UserTypes))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = "0.49";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            "$.irVersion is \"0.49\", which labels a document in which a parameter has inferred content or says why it hasn't, a number is whole or has a step, a table type's column is JSON text, a value may be null for a key it can't use, a value or a result is unknown because the database refuses its SQL, or a source's compatibility level is declared, its collation is given or something is assumed of it, and in this one none does. One in which none does is labelled 0.48.",
            e.Message);
    }

    [Theory]
    [InlineData("@items", "content")]
    [InlineData("@items", "contentNotInferred")]
    [InlineData("@notes", "content")]
    public void Inferred_content_or_why_not_is_refused_beside_another_account_of_the_same_json(string parameter, string beside)
    {
        string? at = null;
        var e = RefusedInferred(json =>
        {
            var (found, path) = GetOrderParameter(json, parameter);
            found[beside] = beside == "content"
                ? JsonNode.Parse("""{ "kind": "string" }""")
                : GetOrderParameter(json, "@notes").Parameter["contentNotInferred"]!.DeepClone();
            at = path;
        });

        Assert.StartsWith(at!, e.Path, StringComparison.Ordinal);
    }
}
