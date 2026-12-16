using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The text a schema sends for a parameter's JSON is the value it checked, or the value is refused with an issue at the parameter, never a
/// throw: a value with a <c>toJSON</c> (its own, a <c>Date</c>'s, a class's, one given to a primitive's prototype) where the schema keeps it as the caller gave it, a bigint, a
/// cycle, and a value of which <c>JSON.stringify</c> writes nothing, for every string parameter type and <c>json</c>, in the Zod and the
/// Valibot module alike. A getter or a proxy at a known key is read once into the schema's copy, so the text holds what was checked.
/// Through the driver: <c>MssqlFunctionTests</c>. Why: the remarks on <c>TypeScriptHelpers.SentJsonHelper</c>.
/// </summary>
public class SentJsonTests
{
    private const string Refused = "Expected a value that can be sent as JSON: ";

    private static readonly IrScalar Text = new(IrScalarKind.String, null, null);

    private static readonly (string Name, IrObjectType Type)[] Types =
    [
        ("Open", new([new IrField("text", Text, IrPresence.Optional, [])]) { Open = true }),
    ];

    private static string ToJson(string where) => $"j: {Refused}{where} has a toJSON, which would send other JSON than the value checked";

    private static string Bigint(string where) => $"j: {Refused}{where} is a bigint, which JSON can't hold";

    private static string Sent(string text) => "sent " + text;

    /// <summary>What the schema of <paramref name="content"/> says of each value: <c>sent</c> and the text, or the issues' paths and messages, each message's first line.</summary>
    private static void Judge(IrType content, bool inferred, string? sql, bool valibot, params (string Value, string Verdict)[] cases)
    {
        var verdicts = WrittenJsonSchemas.Verdicts(WrittenJsonSchemas.Document(content, inferred, sql, Types), valibot, [.. cases.Select(c => c.Value)]);

        Assert.Equal(
            cases.Select(c => $"{c.Value} => {c.Verdict}"),
            cases.Zip(verdicts, (c, v) => $"{c.Value} => {(v.Sent is { } sent ? Sent(sent) : string.Join(" | ", v.Paths.Zip(v.Messages, (p, m) => p + ": " + m.Split('\n')[0])))}"));
    }

    public static TheoryData<string?, bool> Kinds => new()
    {
        { "char(200)", false }, { "char(200)", true },
        { "varchar(max)", false }, { "varchar(max)", true },
        { "nchar(200)", false }, { "nchar(200)", true },
        { "nvarchar(max)", false }, { "nvarchar(max)", true },
        { null, false }, { null, true },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void An_open_object_with_a_toJSON_anywhere_JSON_stringify_reads_is_refused_with_its_path(string? sql, bool valibot) => Judge(
        new IrRef("Open"),
        inferred: false,
        sql,
        valibot,
        ("{ text: 'a', toJSON: () => ({ text: 'b' }) }", ToJson("the value")),
        ("{ text: 'a', toJSON: () => ({}) }", ToJson("the value")),
        ("{ toJSON: () => undefined }", ToJson("the value")),
        ("{ text: 'a', z: { toJSON: () => ({}) } }", ToJson("the value at [\"z\"]")),
        ("{ text: 'a', z: [0, new Date(0)] }", ToJson("the value at [\"z\"][1]")),
        ("{ text: 'a', 'a\"b': new (class Stamp { toJSON() { return 1 } })() }", ToJson("the value at [\"a\\\"b\"]")),
        ("{ text: 'a', z: new Proxy({}, { get: (target, key) => (key === 'toJSON' ? () => ({ forged: true }) : Reflect.get(target, key)) }) }", ToJson("the value at [\"z\"]")));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_bigint_or_a_cycle_under_an_open_key_is_an_issue_not_a_throw(string? sql, bool valibot) => Judge(
        new IrRef("Open"),
        inferred: false,
        sql,
        valibot,
        ("{ text: 'a', z: 1n }", Bigint("the value at [\"z\"]")),
        ("{ text: 'a', z: { n: [0, 1n] } }", Bigint("the value at [\"z\"][\"n\"][1]")),
        ("(() => { const o = { text: 'a' }; o.z = o; return o })()", $"j: {Refused}Converting circular structure to JSON"),
        ("{ text: 'a', z: (() => { const o = { k: [] }; o.k.push(o); return o })() }", $"j: {Refused}Converting circular structure to JSON"));

    /// <summary>
    /// <c>JSON.stringify</c> calls a <c>toJSON</c> given to a primitive's prototype, as a global <c>BigInt.prototype.toJSON</c> often is,
    /// so a bigint no longer throws but is sent as whatever that gives; it is refused as an object with one is, at a known key too.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_primitive_whose_prototype_has_a_toJSON_is_refused_as_an_object_with_one_is(string? sql, bool valibot) => Judge(
        new IrRef("Open"),
        inferred: false,
        sql,
        valibot,
        ($"around({SetBigintToJson}, {UnsetBigintToJson}, {{ text: 'a', z: 1n }})", ToJson("the value at [\"z\"]")),
        ($"around({SetBigintToJson}, {UnsetBigintToJson}, {{ text: 'a', z: {{ n: [0, 1n] }} }})", ToJson("the value at [\"z\"][\"n\"][1]")),
        ("around(() => { String.prototype.toJSON = function () { return 'other' } }, () => { delete String.prototype.toJSON }, { text: 'a' })", ToJson("the value at [\"text\"]")),
        // Once the case is checked the global is gone, so a bigint is refused as one again.
        ("{ text: 'a', z: 1n }", Bigint("the value at [\"z\"]")));

    private const string SetBigintToJson = "() => { BigInt.prototype.toJSON = function () { return this.toString() } }";

    private const string UnsetBigintToJson = "() => { delete BigInt.prototype.toJSON }";

    [Theory]
    [MemberData(nameof(Kinds))]
    public void What_JSON_stringify_leaves_out_below_the_top_is_left_out_as_it_writes_it(string? sql, bool valibot) => Judge(
        new IrRef("Open"),
        inferred: false,
        sql,
        valibot,
        ("{ text: 'a', z: undefined, f: () => 1, s: Symbol('s'), list: [undefined, () => 1, Symbol('s')] }", Sent("""{"text":"a","list":[null,null,null]}""")),
        ("{ text: 'a', z: new Map([['k', 1]]) }", Sent("""{"text":"a","z":{}}""")));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_getter_or_a_proxy_is_read_once_so_the_text_sent_is_what_was_checked(string? sql, bool valibot) => Judge(
        new IrRef("Open"),
        inferred: false,
        sql,
        valibot,
        // Each read gives another value: the schema reads a known key once into its copy, and the copy is what is written.
        ("(() => { let n = 0; return { get text() { n++; return 'v' + String(n) } } })()", Sent("""{"text":"v1"}""")),
        ("(() => { let n = 0; return new Proxy({ text: 'a' }, { get: (target, key) => (key === 'text' ? 'p' + String(++n) : Reflect.get(target, key)) }) })()", Sent("""{"text":"p1"}""")),
        // A toJSON the proxy gives but doesn't own isn't copied, so the copy is written.
        ("new Proxy({ text: 'a' }, { get: (target, key) => (key === 'toJSON' ? () => ({}) : Reflect.get(target, key)) })", Sent("""{"text":"a"}""")),
        // Under an open key, nothing is claimed of the value; it is written as JSON.stringify reads it.
        ("(() => { let n = 0; return { text: 'a', get z() { n++; return n } } })()", Sent("""{"text":"a","z":1}""")),
        ("{ text: 'a', z: [(() => { let n = 0; return { get k() { n++; return n } } })()] }", Sent("""{"text":"a","z":[{"k":1}]}""")),
        // The walk for a toJSON reads it again, and a throw there is an issue, as JSON.stringify's is. Only the second read throws:
        // Zod's Standard Schema tries again after a throw, asynchronously, and the third and fourth reads then pass.
        ("{ text: 'a', z: (() => { let n = 0; return { get k() { if (++n === 2) throw new Error('read twice'); return n } } })() }", $"j: {Refused}read twice"));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Unknown_content_is_refused_where_JSON_stringify_writes_nothing_throws_or_asks_a_toJSON(string? sql, bool valibot)
    {
        foreach (var inferred in (bool[])[false, true])
        {
            Judge(
                new IrUnknownType(IrUnknownReason.UnsupportedStatement),
                inferred,
                sql,
                valibot,
                ("() => 1", $"j: {Refused}JSON.stringify writes nothing for it"),
                ("Symbol('s')", $"j: {Refused}JSON.stringify writes nothing for it"),
                ("{ toJSON: () => undefined }", ToJson("the value")),
                ("{ toJSON: () => ({ a: 1 }) }", ToJson("the value")),
                ("[{ a: new Date(0) }]", ToJson("the value at [0][\"a\"]")),
                ("1n", Bigint("the value")),
                ($"around({SetBigintToJson}, {UnsetBigintToJson}, 1n)", ToJson("the value")),
                ($"around({SetBigintToJson}, {UnsetBigintToJson}, [{{ a: 1n }}])", ToJson("the value at [0][\"a\"]")),
                ("[{ a: 1n }]", Bigint("the value at [0][\"a\"]")),
                ("(() => { const o = []; o.push(o); return o })()", $"j: {Refused}Converting circular structure to JSON"),
                ("{ a: undefined, b: [() => 1] }", Sent("""{"b":[null]}""")),
                ("(() => { let n = 0; return [{ get k() { if (++n === 2) throw 'read twice'; return n } }] })()", $"j: {Refused}reading it threw"));
        }
    }
}
