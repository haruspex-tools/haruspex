using System.Text.Json;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Lowering;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// What the pinned Valibot accepts, observed with <c>tests/emit-check/src/valibot-observations.mjs</c>: the evidence for each choice
/// the Valibot emitter makes where Valibot's own check differs from Zod's (docs/decisions/0197-a-valibot-module-beside-the-zod-one.md). Each test names
/// what it decides. A change of Valibot that changed any of them fails here, before a module it makes unsound is generated.
/// </summary>
public class ValibotObservationTests
{
    private static readonly Lazy<JsonElement> Observations = new(Observe);

    private static JsonElement Observe()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "Valibot was not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // A module whose AnyRowSchema takes { v } of any JSON value, so that the module's own schema of one is observed as written.
        var document = new IrDocument(
            new IrSource("tsql"),
            [new IrObject("s.Any", "Any", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrArray(new IrRef("AnyRow")), [])])],
            new Dictionary<string, IrObjectType> { ["AnyRow"] = new([new IrField("v", new IrAnyJson(), IrPresence.Always, [])]) },
            []);

        // Under accept/, which git ignores, so that the module's import of valibot resolves to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), ValibotEmitter.Emit(document).Expected());
            Assert.True(EmitCheckPackage.TryRun("node", [Path.Combine("src", "valibot-observations.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why), why + "\n" + output);
            using var json = JsonDocument.Parse(output);
            return json.RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The names of a group's observations that hold.</summary>
    private static IEnumerable<string> Holding(string group) =>
        Observations.Value.GetProperty(group).EnumerateObject().Where(p => p.Value.GetBoolean()).Select(p => p.Name).Order(StringComparer.Ordinal);

    /// <summary>The module's own schema of any JSON value takes what <c>JSON.parse</c> gives and nothing else, as <c>z.json()</c> does.</summary>
    [Fact]
    public void The_module_s_schema_of_any_json_value_accepts_every_value_json_parse_gives_and_nothing_else() =>
        Assert.Equal(["array", "boolean", "null", "number", "object", "string"], Holding("json"));

    /// <summary>
    /// <c>v.length</c> and <c>v.maxLength</c> count UTF-16 code units, and <c>v.bytes</c> and <c>v.maxBytes</c> bytes of UTF-8, so a
    /// length in either is written as it is (<c>Facets.Lengths</c>), not as Zod's, which counts code points.
    /// </summary>
    [Fact]
    public void A_length_is_counted_in_utf_16_code_units_and_bytes_in_utf_8() =>
        Assert.Equal(["bytes 2 of é", "length 4", "maxBytes 8", "maxLength 4"], Holding("lengths"));

    /// <summary>
    /// <c>v.object</c>, <c>v.looseObject</c>, <c>v.strictObject</c> and <c>v.record</c> take an array where every key is optional,
    /// reading it as an object of its indexes, so the module writes such an object through a helper (decision 0215); <c>v.object</c> drops
    /// an unknown key and <c>v.strictObject</c> refuses one; <c>v.record</c> and <c>v.looseObject</c> drop a value's own
    /// <c>constructor</c> and <c>prototype</c>, unchecked, unless its entries list them, so each is written through a helper that lists them; <c>v.tuple</c> drops an extra item, so the emitter writes
    /// <c>v.strictTuple</c>, which refuses one; and a key whose schema pipes <c>v.optional</c> into a description stays optional.
    /// </summary>
    [Fact]
    public void Objects_take_arrays_tuples_drop_extra_items_and_a_described_optional_key_stays_optional() =>
        Assert.Equal(
            [
                "a described optional key may be left out", "looseObject drops constructor and prototype", "looseObject gives [{}] as {\"0\":{}}", "looseObject takes []", "object drops an unknown key",
                "object takes [1]", "object takes []", "object with a required length takes [1, 2]",
                "objectWithRest keeps them where they are listed", "record drops constructor and prototype, unchecked", "record gives [{}] as {\"0\":{}}", "record takes [1]",
                "strictObject refuses an unknown key", "strictObject refuses constructor", "strictObject takes []", "strictTuple refuses an extra item", "tuple drops an extra item",
            ],
            Holding("objects"));

    /// <summary>
    /// An optional key named as a member every object inherits is read from the object's prototype where the object lacks it, and refused: why such
    /// a key stops the run (HAR5011, decision 0092). <c>prototype</c> is a member of functions alone.
    /// </summary>
    [Fact]
    public void An_absent_key_named_as_a_member_every_object_inherits_is_checked_as_that_member() =>
        Assert.Equal(["a", "never a", "never prototype", "prototype"], Holding("absent"));

    /// <summary>
    /// The keys an array has beside its indexes, each one a required key of a schema that takes <c>[]</c>: the list that decides which
    /// objects are written against arrays. A Node that gives arrays another member fails here.
    /// </summary>
    [Fact]
    public void An_empty_array_has_the_required_keys_its_prototypes_name_and_no_other() =>
        Assert.Equal(ArrayKeys.Members.Order(StringComparer.Ordinal), Holding("members"));

    /// <summary>
    /// <c>v.number()</c> takes an infinity, which JSON can't hold, so every number is piped through <c>v.finite()</c>;
    /// <c>v.integer()</c> takes a whole number past 2^53, as <c>Number.isInteger</c> does; and <c>v.multipleOf</c>, by <c>%</c>,
    /// refuses true multiples of a decimal step, so a step is checked by the shared exact helper instead.
    /// </summary>
    [Fact]
    public void Numbers_take_an_infinity_and_multiple_of_refuses_true_multiples_of_a_decimal_step() =>
        Assert.Equal(["integer takes 1e300", "number takes Infinity"], Holding("numbers"));

    /// <summary>
    /// Valibot's <c>v.uuid</c> refuses a GUID that isn't an RFC 4122 UUID, which a <c>uniqueidentifier</c> may be, and its ISO checks
    /// refuse a time with seconds and a date-time without an offset, which <c>FOR JSON</c> writes, and take 30 February, so the
    /// emitter writes Zod's own patterns in their place (<see cref="ValibotParityTests"/>).
    /// </summary>
    [Fact]
    public void Valibot_s_own_formats_refuse_what_a_server_writes_so_zod_s_patterns_are_written() =>
        Assert.Equal(["isoDate takes 2026-02-30", "isoTimestamp takes 2026-11-21T09:30:00.1234567+01:00", "uuid takes an RFC 4122 UUID"], Holding("formats"));
}
