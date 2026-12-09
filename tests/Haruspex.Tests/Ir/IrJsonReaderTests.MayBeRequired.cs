using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A key of inferred content that a strict read not certain to run would require (<see cref="IrField.MayBeRequired"/>), and an
/// array whose null item such a read would fail on (<see cref="IrArray.ItemsMayBeNonNull"/>) (0.49): each written only when true,
/// and only where it can say something. Why: docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The 0.49 sample's inferred type, whose first field is always there and second optional, marked.</summary>
    private static JsonArray InferredFields(JsonObject json) => json["types"]!["GetOrderItemsJson"]!["fields"]!.AsArray(); // Never null: the sample has the type.

    [Fact]
    public void Both_marks_are_written_and_read_back_equal()
    {
        var json = IrJsonWriter.Write(IrSamples.Inferred);

        Assert.Contains("\"mayBeRequired\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"itemsMayBeNonNull\": true", json, StringComparison.Ordinal);
        Assert.Equal(IrSamples.Inferred, IrJsonReader.Read(json));
    }

    [Fact]
    public void A_key_a_read_may_require_is_written_only_when_true_and_only_on_an_optional_key()
    {
        var e = RefusedInferred(json => InferredFields(json)[1]!["mayBeRequired"] = false);
        Assert.Equal("$.types.GetOrderItemsJson.fields[1].mayBeRequired", e.Path);
        Assert.EndsWith("is false: a key no strict read may require leaves it out.", e.Message, StringComparison.Ordinal);

        e = RefusedInferred(json => InferredFields(json)[0]!["mayBeRequired"] = true);
        Assert.Equal("$.types.GetOrderItemsJson.fields[0].mayBeRequired", e.Path);
        Assert.EndsWith("is given on a key that is always there: it says of an optional key that a read may require it.", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_array_a_read_may_fail_on_a_null_item_of_is_said_only_where_an_item_may_be_null()
    {
        var e = RefusedInferred(json =>
        {
            var array = GetOrderParameter(json, "@items").Parameter["inferredContent"]!["variants"]![1]!.AsObject(); // Never null: the sample's content is a union of two.
            array.Remove("itemsNullable");
            array.Remove("itemsNullableBecause");
        });

        Assert.EndsWith("is given where no item may be null: it says of a nullable item that a read may fail on it.", e.Message, StringComparison.Ordinal);
    }
}
