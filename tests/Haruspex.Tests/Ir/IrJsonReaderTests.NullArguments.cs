using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of what a NULL argument does to a parameter (0.43, <see cref="IrParameter.RefusedBy"/>,
/// <see cref="IrParameter.AcceptedBecause"/>): the round trip, and <c>refusesNull</c> and the lists agreeing.
/// Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The sample's parameters as JSON, with the refused one and the accepted one found.</summary>
    private static (JsonObject Json, JsonObject Refused, JsonObject Accepted) NullArguments()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Refusing))!.AsObject(); // Never null: the writer writes an object.
        var parameters = json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Select(p => p!.AsObject()).ToList(); // Never null: every object has parameters.
        return (json, parameters.Single(p => p.ContainsKey("refusedBy")), parameters.Single(p => p.ContainsKey("acceptedBecause")));
    }

    [Fact]
    public void A_refused_and_an_accepted_parameter_read_back_equal()
    {
        var json = IrJsonWriter.Write(IrSamples.Refusing);
        Assert.Equal(IrSamples.Refusing, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_parameter_that_says_nothing_writes_nothing()
    {
        Assert.DoesNotContain("\"refusedBy\"", IrJsonWriter.Write(IrSamples.Documented), StringComparison.Ordinal);
        Assert.DoesNotContain("null-accepted", IrJsonWriter.Write(IrSamples.Documented), StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_parameter_without_refuses_null_or_with_it_false_is_refused()
    {
        var (json, refused, _) = NullArguments();
        refused.Remove("refusesNull");
        var missing = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
        refused["refusesNull"] = false;
        var written = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".refusesNull", missing.Path, StringComparison.Ordinal);
        Assert.Contains("is missing, but refusedBy is given", missing.Message, StringComparison.Ordinal);
        Assert.Contains("is false, which is never written", written.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_parameter_with_reasons_it_is_accepted_is_refused()
    {
        var (json, refused, accepted) = NullArguments();
        refused["acceptedBecause"] = accepted["acceptedBecause"]!.DeepClone();

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".acceptedBecause", e.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_parameter_with_no_error_is_refused()
    {
        var (json, refused, _) = NullArguments();
        refused["refusedBy"] = new JsonArray();

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Contains("a refused parameter names what refuses it", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_parameter_refused_null_is_refused()
    {
        var (json, refused, _) = NullArguments();
        refused["output"] = true;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".refusesNull", e.Path, StringComparison.Ordinal);
        Assert.Contains("an OUTPUT parameter, which is never refused NULL", e.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An OUTPUT or table-valued parameter's NULL argument is never tested, so one that says why NULL is accepted is refused, as one
    /// that refuses NULL is: the reasons would be a claim no inference made.
    /// </summary>
    [Theory]
    [InlineData("output", "an OUTPUT")]
    [InlineData("tableType", "a table-valued")]
    public void An_output_or_table_valued_parameter_with_reasons_null_is_accepted_is_refused(string key, string kind)
    {
        var (json, _, accepted) = NullArguments();
        if (key == "output")
            accepted["output"] = true;
        else
            accepted["tableType"] = "sales.line_list";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".acceptedBecause", e.Path, StringComparison.Ordinal);
        Assert.Contains($"is given for {kind} parameter, whose NULL argument is never tested", e.Message, StringComparison.Ordinal);
    }

    /// <summary>A table-valued parameter is never OUTPUT: SQL Server can't declare one (error 352), so the reader refuses it, saying why.</summary>
    [Fact]
    public void An_output_table_valued_parameter_is_refused_with_the_server_s_error()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.NullDefault))!.AsObject(); // Never null: the writer writes an object.
        json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Single(p => p!["tableType"] is not null)!["output"] = true;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".output", e.Path, StringComparison.Ordinal);
        Assert.Contains("which SQL Server can't declare OUTPUT (error 352", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_s_reason_of_another_rule_is_refused()
    {
        var (json, _, accepted) = NullArguments();
        accepted["acceptedBecause"]![0]!["rule"] = "parameter"; // Never null: the sample's accepted parameter has one reason.

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.EndsWith(".acceptedBecause[0].rule", e.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_field_s_reason_of_the_rule_null_accepted_is_refused()
    {
        var (json, _, _) = NullArguments();
        var field = json["types"]!["FindOrdersRow"]!["fields"]!.AsArray().First(f => f!["nullable"]!.GetValue<bool>())!; // Never null: the sample's FindOrdersRow has a nullable field.
        field["nullableBecause"]![0]!["rule"] = "null-accepted";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Contains("a reason only a parameter is given", e.Message, StringComparison.Ordinal);
    }
}
