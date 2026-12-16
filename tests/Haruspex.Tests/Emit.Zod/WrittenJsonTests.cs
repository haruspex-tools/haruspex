using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// JSON a schema writes for a <c>json</c> parameter is refused where SQL Server's <c>json</c> type was observed to refuse it
/// (<c>MssqlFunctionTests</c> sends the same values through the generated functions): past 128 levels, past a key of 7998 bytes and for
/// a scalar at the top, in the Zod and the Valibot module alike. The text sent is what is checked, so what <c>JSON.stringify</c> leaves
/// out counts as it is written; a value with a <c>toJSON</c> is refused before that (<c>SentJsonTests</c>). Only where its type may pass a
/// limit (<c>JsonTypeLimitsTests</c>).
/// Why: docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
/// </summary>
public class WrittenJsonTests
{
    private const string Levels = "Nested more than 128 levels deep, the most the json type takes (error 13645)";
    private const string Key = "A key of more than 7998 bytes of UTF-8 as written, the most the json type takes (error 13646)";
    private const string Scalar = "A scalar at the top, where the json type takes an object or an array (error 13609)";

    private static string ToJson(string where) => $"Expected a value that can be sent as JSON: {where} has a toJSON, which would send other JSON than the value checked";

    private static readonly IrScalar Text = new(IrScalarKind.String, null, null);
    private static readonly IrScalar Number = new(IrScalarKind.Number, null, null);

    private static readonly (string Name, IrObjectType Type)[] Types =
    [
        ("Open", Object(("note", Text)) with { Open = true }),
        ("Line", Object(("extra", new IrAnyJson()))),
        ("Order", Object(("lines", new IrArray(new IrRef("Line"))))),
        ("Closed", Object(("note", Text), ("counts", new IrArray(Number)))),
    ];

    private static IrObjectType Object(params (string Name, IrType Type)[] fields) => new([.. fields.Select(f => new IrField(f.Name, f.Type, IrPresence.Optional, []))]);

    private static IrDocument Document(IrType content, bool inferred = false, string? sql = null) => WrittenJsonSchemas.Document(content, inferred, sql, Types);

    private static void Judge(bool valibot, IrType content, bool inferred, params (string Value, string? Refused)[] cases)
    {
        var said = WrittenJsonSchemas.Says(Document(content, inferred), valibot, [.. cases.Select(c => c.Value)]);

        Assert.Equal(
            cases.Select(c => $"{c.Value}: {c.Refused ?? "accepted"}"),
            cases.Zip(said, (c, issues) => $"{c.Value}: {(issues.Count == 0 ? "accepted" : string.Join("; ", issues))}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Any_JSON_is_refused_past_each_limit_and_taken_just_inside_it(bool valibot) => Judge(
        valibot,
        new IrAnyJson(),
        inferred: false,
        ("nested(128)", null), ("nested(129)", Levels), ("[nested(127), nested(127)]", null),
        ("nested(127, {})", null), ("nested(128, {})", Levels), ("nested(128, 5)", null), ("{ a: ['['.repeat(200)] }", null),
        ("{ ['k'.repeat(7998)]: 1 }", null), ("{ ['k'.repeat(7999)]: 1 }", Key), ("['k'.repeat(7999)]", null),
        ("{ ['é'.repeat(3999)]: 1 }", null), ("{ ['é'.repeat(4000)]: 1 }", Key),
        ("{ ['中'.repeat(2666)]: 1 }", null), ("{ ['中'.repeat(2666) + 'a']: 1 }", Key),
        ("{ ['😀'.repeat(1999)]: 1 }", null), ("{ ['😀'.repeat(2000)]: 1 }", Key),
        ("{ ['\\n'.repeat(3999)]: 1 }", null), ("{ ['\\n'.repeat(4000)]: 1 }", Key), ("{ ['\"'.repeat(4000)]: 1 }", Key),
        ("{ ['\\u0001'.repeat(1333)]: 1 }", null), ("{ ['\\u0001'.repeat(1334)]: 1 }", Key),
        ("{ ['\\ud800'.repeat(1333)]: 1 }", null), ("{ ['\\ud800'.repeat(1334)]: 1 }", Key),
        ("[{ a: 1 }, { b: [{ ['k'.repeat(7999)]: 1 }] }]", Key),
        ("5", Scalar), ("'text'", Scalar), ("false", Scalar), ("null", null)); // A null value is the parameter's NULL, not JSON.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_open_object_is_checked_as_JSON_stringify_writes_it(bool valibot) => Judge(
        valibot,
        new IrRef("Open"),
        inferred: false,
        ("{ z: nested(127) }", null), ("{ z: nested(128) }", Levels),
        ("{ ['k'.repeat(7998)]: 1 }", null), ("{ ['k'.repeat(7999)]: 1 }", Key), ("{ ['k'.repeat(7999)]: undefined }", null),
        ("{ z: nested(126, { gone: undefined }) }", null), ("{ z: nested(127, { gone: undefined }) }", Levels),
        ("{ z: { toJSON: () => nested(127) } }", ToJson("the value at [\"z\"]")), ("{ z: { deep: nested(200), toJSON: () => 1 } }", ToJson("the value at [\"z\"]")),
        ("{ z: new Map([['k'.repeat(7999), 1]]) }", null), ("{ z: new Date(0) }", ToJson("the value at [\"z\"]")),
        ("{ toJSON: () => 5 }", ToJson("the value")), ("{ toJSON: () => [5] }", ToJson("the value")));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_part_of_any_JSON_counts_the_levels_round_it(bool valibot, bool inferred) => Judge(
        valibot,
        new IrRef("Order"),
        inferred,
        ("{ lines: [{ extra: nested(125) }] }", null), ("{ lines: [{ extra: nested(126) }] }", Levels),
        ("{ lines: [{}, { extra: { ['k'.repeat(7998)]: 1 } }] }", null), ("{ lines: [{}, { extra: { ['k'.repeat(7999)]: 1 } }] }", Key));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_map_s_keys_are_checked(bool valibot) => Judge(
        valibot,
        new IrArray(new IrRecord(Number, [])),
        inferred: false,
        ("[{ ['k'.repeat(7998)]: 1 }]", null), ("[{ a: 1 }, { ['k'.repeat(7999)]: 1 }]", Key));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_number_both_checks_refuse_is_one_issue_with_the_number_s_own_message(bool valibot) => Judge(
        valibot,
        new IrAnyJson(),
        inferred: false,
        ("[1e29]", "The json type refuses 1e+29, past 1e28 (error 1007)"), ("[1e-11]", "The json type rounds 1e-11 to 10 decimal places"), ("[1e29, nested(128)]", "The json type refuses 1e+29, past 1e28 (error 1007)"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_number_JSON_rawJSON_writes_is_refused_only_where_the_type_changes_or_refuses_it(bool valibot) => Judge(
        valibot,
        new IrRef("Open"),
        inferred: false,
        ("{ z: JSON.rawJSON('1.00000000000e-1') }", null), ("{ z: JSON.rawJSON('12345678901234567890.123456789012345678') }", null),
        ("{ z: JSON.rawJSON('1.23456789012e0') }", "The json type rounds 1.23456789012e0 to 10 decimal places"),
        ("{ z: JSON.rawJSON('1e29') }", "The json type refuses 1e29, past 1e28 (error 1007)"),
        ("{ z: 3.8e22 }", "The json type would store 3.8e+22 as 3.7999999999999996e+22, a slightly different number"),
        ("{ z: JSON.rawJSON('1.' + '0'.repeat(126)) }", null), ("{ z: JSON.rawJSON('1.' + '0'.repeat(127)) }", $"The json type refuses 1.{new string('0', 127)}, a number of more than 128 characters (error 13648)"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JSON_that_can_pass_no_limit_is_checked_for_its_numbers_alone(bool valibot)
    {
        var closed = WrittenJsonSchemas.Module(Document(new IrRef("Closed")), valibot);
        Assert.Contains("jsonTypeChanges(text) === undefined", closed, StringComparison.Ordinal);
        Assert.DoesNotContain("jsonTypeRefuses", closed, StringComparison.Ordinal);
        Assert.DoesNotContain("Also refused", closed, StringComparison.Ordinal);

        var open = WrittenJsonSchemas.Module(Document(new IrRef("Open")), valibot);
        Assert.Contains("(jsonTypeChanges(text) ?? jsonTypeRefuses(text)) === undefined", open, StringComparison.Ordinal);
        Assert.Contains("Also refused: a scalar at the top, more than 128 levels of nesting and a key of more than 7998 bytes. */", open, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_nvarchar_parameter_s_JSON_passes_the_json_type_s_limits(bool valibot)
    {
        // The server takes the text as a string, whatever it holds.
        var document = Document(new IrAnyJson(), sql: "nvarchar(max)");

        Assert.DoesNotContain("jsonType", WrittenJsonSchemas.Module(document, valibot), StringComparison.Ordinal);
        Assert.All(WrittenJsonSchemas.Says(document, valibot, "nested(200)", "{ ['k'.repeat(7999)]: 1 }", "5"), Assert.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_split_modules_each_file_that_calls_a_check_defines_it(bool valibot)
    {
        var any = Document(new IrAnyJson()).Objects[0];
        var closed = Document(new IrArray(Number)).Objects[0];
        var document = new IrDocument(new IrSource("tsql"), [any with { Id = "outlet.take_any", Name = "OutletTakeAny" }, closed with { Id = "outpost.take_counts", Name = "OutpostTakeCounts" }], new Dictionary<string, IrObjectType>(StringComparer.Ordinal), []);
        var modules = IrModules.Of(document, document.Objects.ToDictionary(o => o.Id, o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var files = valibot ? ValibotEmitter.Emit(document, new ValibotOptions(), modules).Expected() : ZodEmitter.Emit(document, new ZodOptions(), modules).Expected();

        foreach (var (name, only) in (ReadOnlySpan<(string, string[])>)[("jsonTypeChanges", ["outlet", "outpost"]), ("jsonTypeRefuses", ["outlet"])])
        {
            Assert.Equal(only, With(name + "(text)"));
            Assert.Equal(only, With("const " + name + " = "));
        }

        IEnumerable<string> With(string text) => files.Where(f => f.Value.Contains(text, StringComparison.Ordinal)).Select(f => f.Key).Order(StringComparer.Ordinal);
    }
}
