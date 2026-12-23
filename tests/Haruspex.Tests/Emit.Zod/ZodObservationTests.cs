using System.Text.Json;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// What the pinned Zod accepts, observed with <c>tests/emit-check/src/zod-observations.mjs</c>: <c>z.json()</c>, which any JSON
/// is written as (docs/decisions/0094-any-json-is-a-type-of-its-own.md), and the ISO checks of dates and times against the forms
/// RFC 3339 allows, which decide how a column's declared <c>format</c> is read (the config layer's <c>DeclaredSchema</c>), and
/// <c>z.number()</c> on what a vector parameter's items may be (docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md).
/// </summary>
public class ZodObservationTests
{
    private static JsonElement Observed()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "Zod was not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        Assert.True(EmitCheckPackage.TryRun("node", [Path.Combine("src", "zod-observations.mjs")], RepositoryPaths.EmitCheck, out var output, out var why), why);
        using var document = JsonDocument.Parse(output);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Z_json_accepts_every_value_json_parse_gives_and_nothing_else()
    {
        var json = Observed().GetProperty("json");

        Assert.Equal(
            ["array", "boolean", "null", "number", "object", "string"],
            json.EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_string_s_length_is_counted_in_code_points_as_json_schema_counts_it_a_lone_surrogate_as_one()
    {
        var lengths = Observed().GetProperty("lengths");

        // Two characters outside the Basic Multilingual Plane are four UTF-16 code units and two code points; a lone surrogate
        // and a letter are two of each. At exactly n code points a maximum or minimum of n holds, and at n + 1 it doesn't.
        Assert.Equal((4, 2), (lengths.GetProperty("astral units").GetInt32(), lengths.GetProperty("lone units").GetInt32()));
        Assert.Equal(
            ["astral max 2", "astral min 2", "lone max 2", "lone min 2"],
            lengths.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.True).Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// An optional key named as a member every object inherits is read from the object's prototype where the object lacks it, and refused: why such
    /// a key stops the run (HAR5011, decision 0092). <c>prototype</c> is a member of functions alone.
    /// </summary>
    [Fact]
    public void An_absent_key_named_as_a_member_every_object_inherits_is_checked_as_that_member() =>
        Assert.Equal(["a", "never a", "never prototype", "prototype"], Observed().GetProperty("absent").EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name).Order(StringComparer.Ordinal));

    [Fact]
    public void The_iso_checks_refuse_forms_rfc_3339_allows_a_time_s_offset_a_lower_case_t_and_a_leap_second()
    {
        var iso = Observed().GetProperty("iso");

        Assert.Equal(
            ["date 2026-11-21", "date-time 2026-11-21T09:00:00Z", "time 09:00:00"],
            iso.EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Z_number_refuses_nan_and_infinity_and_the_bound_a_vector_s_item_is_held_to_is_the_greatest_double_a_real_keeps()
    {
        var numbers = Observed().GetProperty("numbers");
        string Of(string name)
        {
            var n = numbers.GetProperty(name);
            return $"{n.GetProperty("accepted").GetBoolean()} {n.GetProperty("bounded").GetBoolean()} {n.GetProperty("stringified").GetString()} {n.GetProperty("finiteAsReal").GetBoolean()}";
        }

        // NaN and the infinities are refused, which JSON.stringify would write as null (13670 at the server). -0 and the least
        // double are numbers, sent as 0 and 5e-324, which the server takes as 0. The bound, written as the generator writes it,
        // is read as the greatest double whose nearest real is finite, so it takes that double and refuses the next, exactly as the
        // server does (42241, VectorParameterObservationTests).
        Assert.Equal("False False [null] False", Of("nan"));
        Assert.Equal("False False [null] False", Of("infinity"));
        Assert.Equal("False False [null] False", Of("minusInfinity"));
        Assert.Equal("True True [0] True", Of("minusZero"));
        Assert.Equal("True True [5e-324] True", Of("least"));
        Assert.Equal("True True [3.4028235677973362e+38] True", Of("kept"));
        Assert.Equal("True False [3.4028235677973366e+38] False", Of("next"));
    }
}
