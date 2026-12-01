using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a refused parameter's NULL default (0.45, <see cref="IrParameter.DefaultRefused"/>): the round
/// trip, and <c>defaultRefused</c> only true, only beside <c>refusesNull</c> and a default.
/// Why: docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The sample as JSON, with its parameter whose default is a NULL it refuses found.</summary>
    private static (JsonObject Json, JsonObject Parameter) NullDefault()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.NullDefault))!.AsObject(); // Never null: the writer writes an object.
        var parameters = json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Select(p => p!.AsObject()); // Never null: every object has parameters.
        return (json, parameters.Single(p => p.ContainsKey("defaultRefused")));
    }

    private static IrFormatException RefusedNullDefault(JsonObject json) => Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

    [Fact]
    public void A_refused_parameter_s_null_default_reads_back_equal()
    {
        var json = IrJsonWriter.Write(IrSamples.NullDefault);
        Assert.Equal(IrSamples.NullDefault, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
        Assert.False(IrJsonReader.Read(json).Objects.Single(o => o.Id == "sales.get_order").Parameters[0].MayBeLeftOut);
    }

    [Fact]
    public void A_null_default_false_is_refused()
    {
        var (json, parameter) = NullDefault();
        parameter["defaultRefused"] = false;

        Assert.Contains("is false, which is never written", RefusedNullDefault(json).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_default_without_a_default_is_refused()
    {
        var (json, parameter) = NullDefault();
        parameter["hasDefault"] = false;

        Assert.Contains("only a parameter with a default has a refused one", RefusedNullDefault(json).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_default_of_a_parameter_not_refused_is_refused()
    {
        var (json, parameter) = NullDefault();
        parameter.Remove("refusesNull");
        parameter.Remove("refusedBy");

        var e = RefusedNullDefault(json);

        Assert.EndsWith(".defaultRefused", e.Path, StringComparison.Ordinal);
        Assert.Contains("a refused default is said only of a refused parameter", e.Message, StringComparison.Ordinal);
    }
}
