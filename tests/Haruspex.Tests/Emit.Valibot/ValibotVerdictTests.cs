using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Haruspex.Tests.Emit.Zod;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// What the generated Valibot decides, run in Node against the pinned Valibot (<c>tests/emit-check/src/schema-verdicts.mjs</c>): the
/// cases the Zod modules are held to (<see cref="ZodVerdictTests"/>), and those where Valibot's own checks differ from Zod's and the
/// emitter makes up the difference: a number that isn't finite, a decimal's places, a never-null column given null, a tuple's extra
/// item, a key the parameters don't list, and a parameter's length in UTF-16 code units. The stated limits of decision 0197 are pinned as they are, so that a change to them is seen.
/// </summary>
public class ValibotVerdictTests
{
    private static readonly IrFactSource Type = new(IrFactSourceKind.Type, "decimal");
    private static readonly IrNullReason Null = new(IrNullRule.Unknown, "p.sql:1:1");

    [Fact]
    public void Each_schema_accepts_what_the_server_and_the_driver_hand_over_and_refuses_the_forms_they_never_do() =>
        ZodVerdictTests.Verdicts(
            "module.ts",
            ValibotEmitter.Emit(ZodVerdictTests.Document()).Expected(),
            new JsonArray([.. ZodVerdictTests.Cases.Select(c => ZodVerdictTests.Case("schema", ValibotModule.SchemaOf(c.Type), c.Value, c.Accepted))]));

    private static IrScalar Decimal(int precision, int scale) =>
        new(IrScalarKind.Number, IrFormat.Decimal, $"decimal({precision},{scale})", new IrFacets(Digits: new IrDigits(precision, scale, Type)));

    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrScalar Float = new(IrScalarKind.Number, IrFormat.Float, "float");

    /// <summary><c>nvarchar(5)</c>: five UTF-16 code units, which the server cuts a longer parameter's value to.</summary>
    private static readonly IrScalar Nvarchar5 = new(IrScalarKind.String, null, "nvarchar(5)",
        new IrFacets(Length: new IrLength(5, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, "nvarchar"))));

    /// <summary>The rows: each a procedure's result, its fields named as the cases name them.</summary>
    private static readonly Dictionary<string, (IrEncoding Encoding, IrField[] Fields)> Rows = new(StringComparer.Ordinal)
    {
        ["MoneyRow"] = (IrEncoding.Rowset, [new("v", Decimal(9, 2), IrPresence.Always, [])]),
        ["MoneyJsonRow"] = (IrEncoding.Json, [new("v", Decimal(9, 2), IrPresence.Always, [])]),
        ["Wide23Row"] = (IrEncoding.Rowset, [new("v", Decimal(38, 23), IrPresence.Always, [])]),
        ["IntRow"] = (IrEncoding.Rowset, [new("v", Int, IrPresence.Always, [])]),
        ["NullIntRow"] = (IrEncoding.Rowset, [new("v", Int, IrPresence.Always, [Null])]),
        ["OuterRow"] = (IrEncoding.Json, [new("v", new IrRef("Inner"), IrPresence.Always, [])]),
        ["MapRow"] = (IrEncoding.Json, [new("v", new IrRecord(Int, []), IrPresence.Always, [])]),
        ["FloatRow"] = (IrEncoding.Rowset, [new("v", Float, IrPresence.Always, [])]),
        ["PairRow"] = (IrEncoding.Json, [new("v", new IrTuple([new IrElement(Int, []), new IrElement(Int, [])]), IrPresence.Always, [])]),
    };

    private static JsonObject Number(string text) => new() { ["$number"] = text };

    /// <summary>
    /// A rowset's decimal(38, 23) as the driver gives it: the unscaled integer divided by 10^23, both doubles, so the result is
    /// seldom the double nearest the decimal, and the step check is a note, not a check (decision 0197).
    /// </summary>
    private static double Driver23(string digits) => (double)BigInteger.Parse(digits, CultureInfo.InvariantCulture) / 1e23;

    private static readonly (string Schema, JsonNode? Value, bool Accepted)[] Cases =
    [
        // A decimal's places are checked exactly, on the text JSON.stringify writes; a number that isn't finite is refused.
        ("MoneyRow", 1.25, true),
        ("MoneyRow", -9999999.99, true),
        ("MoneyRow", 0.3, true),
        ("MoneyRow", 1.255, false),
        ("MoneyRow", 0.001, false),
        ("MoneyRow", "1.25", false),
        ("MoneyRow", Number("Infinity"), false),
        ("MoneyRow", Number("-Infinity"), false),
        ("MoneyRow", Number("NaN"), false),
        ("MoneyJsonRow", 12.5, true),
        ("MoneyJsonRow", 12.505, false),

        // Zod's tolerance takes 0.1 + 0.2 as a multiple of 0.01, and the exact check doesn't. Neither the driver nor JSON.parse
        // gives this double for a decimal(9, 2): each gives the double nearest the value, which JSON.stringify writes as 0.3 (decision
        // 0197). In a parameter, where the caller makes the double, both modules check exactly (decision 0202).
        ("MoneyRow", 0.1 + 0.2, false),

        // At scale 23 the step is a note: what the driver gives is accepted, whatever its places (a stated limit, decision 0197).
        ("Wide23Row", Driver23("12345678901234567890123"), true),
        ("Wide23Row", Driver23("1"), true),
        ("Wide23Row", Driver23("99999999999999999999999999999999999999"), true),
        ("Wide23Row", 1.5e-24, true),

        // A column never null refuses null; one that may be null takes it.
        ("IntRow", 1, true),
        ("IntRow", null, false),
        ("IntRow", 1.5, false),
        ("IntRow", 2147483648, false),
        ("NullIntRow", null, true),

        // No array is an object, though Valibot's own object takes one that has every key it requires (decision 0215).
        ("OuterRow", new JsonObject(), true),
        ("OuterRow", new JsonArray(), false),
        ("OuterRow", new JsonObject { ["a"] = 1 }, true),
        ("OuterRow", new JsonObject { ["a"] = "x" }, false),

        // A float is any finite double: v.number() takes an infinity, which neither the driver nor JSON gives (decision 0197).
        ("FloatRow", 1.5e300, true),
        ("FloatRow", Number("Infinity"), false),
        ("FloatRow", Number("-Infinity"), false),
        ("FloatRow", Number("NaN"), false),

        // A tuple holds its items and no more: v.tuple drops an extra item, where Zod's z.tuple refuses it (decision 0197).
        ("PairRow", new JsonArray(1, 2), true),
        ("PairRow", new JsonArray(1, 2, 3), false),
        ("PairRow", new JsonArray(1), false),

        // Nor is one a record.
        ("MapRow", new JsonObject { ["x"] = 1 }, true),
        ("MapRow", new JsonArray(), false),
        ("MapRow", new JsonArray(1, 2), false),
        ("MapRow", new JsonArray("a"), false),
        ("MapRow", new JsonObject { ["x"] = "a" }, false),
    ];

    /// <summary>A procedure for each row, returning it, and one taking an int, whose parameters are checked strictly.</summary>
    private static IrDocument Document() => new(
        new IrSource("tsql"),
        [
            .. Rows.Select(r => new IrObject($"s.{r.Key}", r.Key[..^"Row".Length], IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(r.Value.Encoding, new IrArray(new IrRef(r.Key)), [])])),
            new IrObject("s.Take", "Take", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@a", Int, false, new IrPassedIn())], []),
            new IrObject("s.Name", "Name", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@s", Nvarchar5, false, new IrPassedIn())], []),
        ],
        new Dictionary<string, IrObjectType>(Rows.ToDictionary(r => r.Key, r => new IrObjectType([.. r.Value.Fields])), StringComparer.Ordinal)
        {
            ["Inner"] = new([new IrField("a", Int, IrPresence.OmittedWhenNull, [Null])]),
        },
        []);

    [Fact]
    public void Each_schema_decides_as_the_server_requires_where_valibot_s_own_checks_differ_from_zod_s()
    {
        JsonArray cases =
        [
            .. Cases.Select(c => ZodVerdictTests.Case("schema", ValibotModule.SchemaOf(c.Schema), c.Value, c.Accepted)),

            // The parameters take the keys they list and no other; a key not listed is refused, not dropped.
            Parameters(new JsonObject { ["a"] = 1 }, true),
            Parameters(new JsonObject { ["a"] = 1, ["b"] = 2 }, false),
            Parameters(new JsonObject { ["a"] = 2147483648 }, false),

            // nvarchar(5) holds five UTF-16 code units: an emoji takes two, so 'abcd😀' is six, which the server would cut short,
            // and 'abc😀' is five.
            Parameters("Name", new JsonObject { ["s"] = "abc\U0001F600" }, true),
            Parameters("Name", new JsonObject { ["s"] = "abcd\U0001F600" }, false),
            Parameters("Name", new JsonObject { ["s"] = "abcde" }, true),
            Parameters("Name", new JsonObject { ["s"] = "abcdef" }, false),
        ];
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(Document()).Expected(), cases);
    }

    private static JsonObject Parameters(JsonObject value, bool accepted) => Parameters("Take", value, accepted);

    private static JsonObject Parameters(string procedure, JsonObject value, bool accepted) => new()
    {
        ["schema"] = ValibotModule.SchemaOf(ValibotModule.ParametersOf(procedure)),
        ["value"] = value,
        ["accepted"] = accepted,
    };

    /// <summary>
    /// A row of a map of numbers, an open object, an open object that lists <c>constructor</c> itself, and any JSON.
    /// </summary>
    private static IrDocument AnyKeys() => new(
        new IrSource("tsql"),
        [new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrArray(new IrRef("Row")), [])])],
        new Dictionary<string, IrObjectType>
        {
            ["Row"] = new(
            [
                new IrField("map", new IrRecord(Int, []), IrPresence.Optional, []), new IrField("open", new IrRef("Open"), IrPresence.Optional, []),
                new IrField("listed", new IrRef("Listed"), IrPresence.Optional, []), new IrField("any", new IrAnyJson(), IrPresence.Optional, []),
            ]),
            ["Open"] = new([new IrField("model", new IrScalar(IrScalarKind.String, null, null), IrPresence.Always, [])]) { Open = true },
            ["Listed"] = new([new IrField("constructor", Int, IrPresence.Always, [])]) { Open = true },
        },
        []);

    /// <summary>
    /// A map, an open object and any JSON keep every key and check every value of theirs, <c>constructor</c> and <c>prototype</c> included, which
    /// Valibot's own drop unchecked. The Zod module is held to the same cases.
    /// </summary>
    [Theory]
    [InlineData("""{"map":{"a":1,"constructor":2,"prototype":3}}""", true)]
    [InlineData("""{"map":{"prototype":3}}""", true)]
    [InlineData("""{"map":{"a":1,"constructor":"x"}}""", false)]
    [InlineData("""{"map":{"constructor":1,"prototype":"x"}}""", false)]
    [InlineData("""{"map":{"constructor":1,"a":"x"}}""", false)]
    [InlineData("""{"open":{"model":"m","constructor":"Lodge","prototype":null,"wheels":4}}""", true)]
    [InlineData("""{"open":{"model":"m","prototype":null}}""", true)]
    [InlineData("""{"open":{"model":1,"constructor":"Lodge"}}""", false)]
    [InlineData("""{"listed":{"constructor":1,"prototype":"x"}}""", true)]
    [InlineData("""{"listed":{"constructor":"x","prototype":"x"}}""", false)]
    [InlineData("""{"any":{"constructor":[{"prototype":{"constructor":null}}]}}""", true)]
    public void A_value_of_any_keys_keeps_and_checks_every_key(string row, bool accepted)
    {
        JsonArray Cases() => [new JsonObject { ["schema"] = "RowSchema", ["value"] = JsonNode.Parse(row), ["accepted"] = accepted, ["kept"] = accepted }];
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(AnyKeys()).Expected(), Cases());
        ZodVerdictTests.Verdicts("module.ts", ZodEmitter.Emit(AnyKeys()).Expected(), Cases());
    }
}
