using System.Globalization;
using Haruspex.Collections;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Valibot.Model.ValibotExpression;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>
/// Each IR type as a Valibot expression, read as its encoding delivers it: the second stage's work on one type. It decides what
/// each fact becomes in Valibot; it writes no text.
/// </summary>
/// <param name="types">The document's named types, whose keys a union's variants are told apart by.</param>
/// <param name="graph">Which of them lie on one cycle.</param>
/// <param name="schemaOf">The binding each named type's schema is declared under: its own, or that of the shape it shares.</param>
/// <param name="sent">
/// Whether the values are JSON a caller sends as a parameter's inferred content, which <c>JSON.stringify</c> writes: a
/// <c>bigint</c> is then a safe integer, since a JavaScript number past 2^53 isn't the integer its caller wrote
/// (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
/// </param>
/// <param name="declared">
/// Whether the values are JSON a caller sends as a parameter's declared content, and nothing else: a number's declared bounds are
/// then checked exactly on the caller's double, which <c>JSON.stringify</c> writes, rather than as a value <c>JSON.parse</c> read
/// (docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md).
/// </param>
/// <param name="objects">
/// How each named type's object treats a key it doesn't list, strict or loose, which an object spreading its entries keeps
/// (<see cref="IrVariants"/>); and whether its schema refers to itself, so that it has no entries to spread but its fields'
/// (<see cref="ValibotModule.FieldsOf"/>). Null when no union needs it, which only the comparison of shapes does.
/// </param>
/// <param name="lazy">The named types whose references are written <c>v.lazy(() =&gt; …)</c>: those of a cycle, inside it.</param>
/// <param name="jsonValue">The name of the module's schema of any JSON value (<see cref="ValibotModule.JsonValue"/>).</param>
internal sealed class TypeLowering(
    IReadOnlyDictionary<string, IrObjectType> types,
    IrTypeGraph graph,
    Func<string, string> schemaOf,
    bool sent = false,
    bool declared = false,
    Func<string, ObjectKind>? objects = null,
    IReadOnlySet<string>? lazy = null,
    string jsonValue = ValibotModule.JsonValueName)
{
    private readonly IrVariants variants = new(types, graph);

    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, graph, schemaOf, sent: true, objects: objects, lazy: lazy, jsonValue: jsonValue);

    /// <summary>The same lowering for JSON a caller sends as a parameter's declared content, and no result reads (<c>declared</c>).</summary>
    public TypeLowering Declaring => declared ? this : field ??= new TypeLowering(types, graph, schemaOf, declared: true, objects: objects, lazy: lazy, jsonValue: jsonValue);

    /// <summary>The same lowering, with a reference to any of <paramref name="cycle"/> written lazily.</summary>
    public TypeLowering Lazily(IReadOnlySet<string> cycle) => new(types, graph, schemaOf, sent, declared, objects, cycle, jsonValue);

    /// <summary>The schema of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public ValibotExpression Type(IrType type, IrEncoding encoding) => Type(type, encoding, variants.Of(type));

    /// <summary>The schema of <paramref name="type"/>, refusing what <paramref name="refusal"/> says, which tells the variants of a union apart (<see cref="IrVariants"/>).</summary>
    private ValibotExpression Type(IrType type, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead>? reads = null) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => Array(array, Type(array.Items, encoding, refusal?.Child(0))),
        // A strict tuple: v.tuple drops items past its own, where Zod's z.tuple refuses them (observed: ValibotObservationTests).
        IrTuple tuple => V("strictTuple", new ArrayLiteral([.. tuple.Items.Select((e, i) => Nullable(Type(e.Type, encoding, refusal?.Child(i)), e.Nullable, e.Type))])),

        IrRecord record => new PlainRecord(Nullable(Type(record.Values, encoding, refusal?.Child(0)), record.ValuesNullable, record.Values)),
        IrUnion union => Variants(union, encoding, refusal, reads ?? []),
        IrRef reference => refusal is null ? Reference(reference) : Refusing(reference, refusal, encoding),
        IrImport import => new Name(import.Name),

        // What the text holds is JSON, even in a rowset.
        IrJsonText { Content: { } content } => new Noted(new JsonText(Type(content, IrEncoding.Json, refusal?.Child(0))), new ValibotNote("A string holding JSON, checked against the schema inside.")),
        IrJsonText => new Noted(V("string"), new ValibotNote("A string holding JSON.")),

        // The module's own schema of a JSON value accepts every value JSON.parse gives and nothing else, as z.json() does (observed:
        // ValibotObservationTests). An array first, since v.record takes one too.
        IrAnyJson { ObjectOrArray: true } json => new Noted(new Union([V("array", JsonValue), new PlainRecord(JsonValue)]), new ValibotNote(IrFieldText.AnyJson(json, sent))),
        IrAnyJson json => new Noted(JsonValue, new ValibotNote(IrFieldText.AnyJson(json, sent))),
        IrUnknownType unknown => new Noted(V("unknown"), new ValibotNote($"Not known ({IrWireNames.Of(unknown.Reason)}); the IR's unknowns say why.")),
    };

    /// <summary>The module's schema of any JSON value (<see cref="ValibotModule.JsonValue"/>).</summary>
    public Name JsonValue => new(jsonValue);

    /// <summary>
    /// A field's schema. Presence and nullability are separate: a key that is left out when null is <c>v.optional</c>
    /// (never null), a key that is kept as null is <c>v.nullable</c> (never absent), and a key that may be left out whatever its
    /// value, in a document combining two databases, is <c>v.optional</c> of <c>v.nullable</c> when it may be null.
    /// </summary>
    public ValibotExpression Field(IrField field, IrEncoding encoding) => Field(field, Type(field.Type, encoding, variants.Of(field.Type), field.Reads));

    /// <summary>A field's schema whose value is <paramref name="value"/>, with the field's presence and nullability.</summary>
    private static ValibotExpression Field(IrField field, ValibotExpression value)
    {
        return field.Presence switch
        {
            IrPresence.OmittedWhenNull when field.Nullable => value.Optional(),
            IrPresence.Optional => Nullable(value, field.Nullable, field.Type).Optional(),
            _ => Nullable(value, field.Nullable, field.Type),
        };
    }

    /// <summary>The schema a named type is declared under, lazily inside its own cycle.</summary>
    public ValibotExpression Reference(IrRef reference) =>
        lazy is not null && lazy.Contains(reference.Name) ? new Lazy(new Name(schemaOf(reference.Name))) : new Name(schemaOf(reference.Name));

    /// <summary>
    /// An array, with its items' nullability and its length when the IR knows them (<c>json_array</c> and the aggregates; an
    /// array FOR JSON builds has neither).
    /// </summary>
    private static ValibotExpression Array(IrArray array, ValibotExpression items)
    {
        ValibotExpression code = V("array", Nullable(items, array.ItemsNullable, array.Items));
        if (array.MinItems is { } min)
            code = code.Then("minLength", new Number(min.ToString(CultureInfo.InvariantCulture)));
        if (array.MaxItems is { } max)
            code = code.Then("maxLength", new Number(max.ToString(CultureInfo.InvariantCulture)));
        return code;
    }

    /// <summary>
    /// A union, without the variants another already accepts (<see cref="Unions"/>). <c>v.union</c> returns the first variant that
    /// accepts a value, and a <c>v.object</c> strips the keys it doesn't know, so each variant also rejects, at every depth, the keys only
    /// the other variants' objects have at the same place (<see cref="IrVariants"/>). An object takes the variant whose keys it has, and
    /// keeps them all. Keys no variant knows are still stripped (or refused, for strict objects), as everywhere else.
    /// </summary>
    private ValibotExpression Variants(IrUnion union, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead> reads)
    {
        var limit = sent ? IrTextLimit.Of(union, reads) : null;
        return Unions.Of(SupersetsFirst(union.Variants).SelectMany(i => Fitting(union.Variants[i], limit, Type(union.Variants[i], encoding, refusal?.Child(i)), encoding)));
    }

    /// <summary>
    /// A variant of a union in JSON a caller sends, as what the procedure's reads keep of it (<see cref="IrTextLimit"/>): a number that a type it is
    /// read as holds, or whose text fits the text it is read as; and of the booleans both, or only <c>true</c> where <c>false</c> is a
    /// character too long, or none where that text has fewer than four.
    /// </summary>
    private IEnumerable<ValibotExpression> Fitting(IrType variant, IrTextLimit? limit, ValibotExpression schema, IrEncoding encoding) => (variant, limit) switch
    {
        (IrScalar { Kind: IrScalarKind.Number }, { CutsANumber: true }) => [.. limit.Numbers.Select(n => Scalar(n, encoding)), Facets.TextAtMost(schema, limit)],
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(true) => [],
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => [V("literal", new ValibotExpression.Boolean(true))],
        _ => [schema],
    };

    /// <summary>
    /// A named object refusing what <paramref name="refusal"/> says: an object of its own type's entries, each field that refuses more than its
    /// type does written again, and the refused keys, <c>v.object({ ...TSchema.entries, k: v.optional(v.never()) })</c>, strict or loose
    /// as its type is, and strict where it refuses every key its type doesn't list. The named schema still strips wherever else it is used.
    /// </summary>
    private ValibotExpression Refusing(IrRef reference, IrVariantKeys refusal, IrEncoding encoding)
    {
        List<ValibotProperty> properties =
        [
            .. refusal.Fields.Where(f => !f.AsDeclared).Select(f => new ValibotProperty(f.Key, Field(f.Field, Type(f.Field.Type, encoding, f.Refusal, f.Field.Reads)))),
            .. refusal.Keys.Select(k => new ValibotProperty(k, V("never").Optional())),
        ];
        if (properties.Count == 0 && objects?.Invoke(reference.Name).Strict == true)
            return Reference(reference);
        var schema = Spreading(reference.Name, types[reference.Name], properties, encoding);
        return refusal.Closed ? schema with { Strict = true } : schema;
    }

    /// <summary>
    /// <paramref name="name"/>'s object with <paramref name="properties"/> put in its keys' place or after them, as Zod's
    /// <c>.extend</c> does: its schema's entries spread, then the properties, in an object of its kind. A type whose schema refers to
    /// itself has no entries Valibot knows, so its fields' object is spread, and its recursive fields are written again, lazily. One that
    /// holds a union is read from the type's own schema instead (<see cref="Entry"/>): writing it again would come back here for the
    /// same type, without end.
    /// </summary>
    private ObjectSchema Spreading(string name, IrObjectType target, List<ValibotProperty> properties, IrEncoding encoding)
    {
        var kind = objects?.Invoke(name) ?? throw new InvalidOperationException($"A union of {name} needs to know how its object treats other keys.");
        var refusesArrays = ArrayKeys.Fit(target);
        if (!kind.Recursive)
            return new ObjectSchema([.. properties], kind.Strict) { Loose = kind.Loose, RefusesArrays = refusesArrays, Spread = schemaOf(name) };

        // The recursive fields, lazily, unless a property refusing a key already stands in for one.
        var cycle = Lazily(kind.Cycle.ToHashSet(StringComparer.Ordinal));
        var recursive = Keyed(target).Fields
            .Where(f => kind.RecursiveKeys.Contains(f.Key) && !properties.Any(p => p.Key == f.Key))
            .Select(f => new ValibotProperty(f.Key, kind.UnionKeys.Contains(f.Key) ? Entry(name, f.Key, f.Field) : cycle.Field(f.Field, encoding), Recursive: true));
        return new ObjectSchema([.. recursive, .. properties], kind.Strict) { Loose = kind.Loose, RefusesArrays = refusesArrays, Spread = ValibotModule.FieldsOf(name) };
    }

    /// <summary>
    /// The schema <paramref name="name"/>'s own object has at <paramref name="key"/>, read when a value is checked, by which time it is
    /// declared: <c>v.lazy(() =&gt; NodeSchema.entries.next)</c>. An object reads a key as one that may be left out from the schema at
    /// the key itself, so that is said again outside.
    /// </summary>
    private ValibotExpression Entry(string name, string key, IrField field)
    {
        var entry = new LazyEntry(new Name(schemaOf(name)), name, key);
        return LeftOut(field) ? entry.Optional() : entry;
    }

    /// <summary>Whether an object may be without <paramref name="field"/>'s key, which its schema is then <c>v.optional</c> of.</summary>
    internal static bool LeftOut(IrField field) => field.Presence == IrPresence.Optional || (field.Presence == IrPresence.OmittedWhenNull && field.Nullable);

    /// <summary>
    /// The positions of a union's variants, those that take an array first, then those of more keys. <c>v.union</c> returns the
    /// first variant that accepts a value. An array variant takes no object, and an object or a record no array
    /// (<see cref="ArrayKeys"/>), so which of them is first changes no verdict. A <c>v.object</c> strips the
    /// keys it doesn't know, so an object variant whose keys are a subset of another's would accept the other's values and drop
    /// their extra keys. A rowset's columns are always all there, so a row only fits a variant whose keys it has, and putting
    /// more keys first makes the one it takes its own. An array of objects is ordered by its objects. Equal counts keep the IR's order.
    /// </summary>
    private IEnumerable<int> SupersetsFirst(EquatableArray<IrType> variants) =>
        Enumerable.Range(0, variants.Count).OrderByDescending(i => TakesAnArray(variants[i])).ThenByDescending(i => KeyCount(variants[i])).ThenBy(i => i);

    /// <summary>Whether a variant takes an array as an array: an array, a tuple, any JSON object or array, or a union of one.</summary>
    private static bool TakesAnArray(IrType type) => type switch
    {
        IrArray or IrTuple or IrAnyJson { ObjectOrArray: true } => true,
        IrUnion union => union.Variants.Any(TakesAnArray),
        _ => false,
    };

    private int KeyCount(IrType type) => type switch
    {
        IrRef reference when types.TryGetValue(reference.Name, out var target) => target.Fields.Count,
        IrArray array => KeyCount(array.Items),
        _ => 0,
    };

    /// <summary>A value that may be null; <c>v.unknown()</c> already accepts null.</summary>
    private static ValibotExpression Nullable(ValibotExpression value, bool nullable, IrType type) =>
        nullable && type is not IrUnknownType ? value.Nullable() : value;

    /// <summary>
    /// A scalar as the caller receives it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In JSON, SQL Server writes every number as a JSON number, and dates, times and uniqueidentifiers as strings in a fixed
    /// format, so those are validated strings. They are deliberately not converted to <c>Date</c>: a <c>date</c> or an
    /// offset-less <c>datetime2</c> has no time zone, and <c>new Date('2026-11-09')</c> is UTC midnight, which shows as the
    /// previous day west of Greenwich. Conversion could become an emitter option later. Each is held to the form its type is
    /// written in (<see cref="DateTimes.Written"/>), which the differential tests pinned (docs/ir-by-construct.md, "Scalars in JSON"):
    /// seconds always, a fraction of exactly the type's scale, left out when zero, and a zero offset as <c>Z</c>. The ISO checks
    /// alone would accept forms the server never writes, a missing second, or an offset on a type that has none. A type the IR
    /// doesn't spell (a declared result's) keeps the kind's ISO check, Zod's pattern (<see cref="DateTimes"/>). A uniqueidentifier is
    /// any 8-4-4-4-12 group of hex digits, as Zod's <c>z.guid()</c> is, not <c>v.uuid()</c>, which refuses a value that isn't an
    /// RFC 9562 UUID, as a uniqueidentifier need not be.
    /// </para>
    /// <para>
    /// In a rowset, the mssql driver returns dates and times as <c>Date</c> and <c>bigint</c> as a string, because a
    /// JavaScript number cannot hold every 64-bit value. A binary value is a Node <c>Buffer</c> in a rowset and base64 text in
    /// JSON (<see cref="Facets.Bytes"/>).
    /// </para>
    /// </remarks>
    private ValibotExpression Scalar(IrScalar scalar, IrEncoding encoding)
    {
        var json = encoding == IrEncoding.Json;
        return scalar.Kind switch
        {
            IrScalarKind.String => Facets.String(scalar),
            IrScalarKind.Boolean => V("boolean"),
            IrScalarKind.Uuid => Guid,
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime when !json => V("date"),
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime when DateTimes.Written(scalar) is { } written => written,
            IrScalarKind.Date => DateTimes.Date,
            IrScalarKind.Time => DateTimes.Time,
            IrScalarKind.Datetime => scalar.Format switch
            {
                IrFormat.Local => DateTimes.Local,
                IrFormat.Offset => DateTimes.Offset,

                // Without a format the offset is not known, so no format is claimed.
                null => V("string"),
                _ => throw new ArgumentOutOfRangeException(nameof(scalar), scalar.Format, "A date and time's format is local or offset."),
            },
            IrScalarKind.Number => Facets.Number(scalar, json, sent, declared),
            IrScalarKind.Bytes => Facets.Bytes(scalar, json),
            IrScalarKind.Xml => Xml,
            _ => throw new ArgumentOutOfRangeException(nameof(scalar), scalar.Kind, "A scalar kind outside the IR's closed set."),
        };
    }

    /// <summary>
    /// An XML value, as every encoding hands it over: the text the server serialises it to, branded <c>Xml</c> (<c>v.brand</c>) so that plain text
    /// isn't taken for it. It isn't parsed again: the server guarantees it is well formed, and a parser would be a dependency.
    /// Why: docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md.
    /// </summary>
    internal static ValibotExpression Xml { get; } = V("string").Then("brand", new Text("Xml"));

    /// <summary>A uniqueidentifier's text: any 8-4-4-4-12 group of hex digits, Zod's <c>z.guid()</c> pattern as it is.</summary>
    internal static ValibotExpression Guid { get; } =
        V("string").Then("regex", new Pattern("([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})"));

    /// <summary>An object's fields by the key a reader by name finds each under (<see cref="IrKeyedRow.Fields"/>), and whether it is open.</summary>
    private static (List<(string Key, IrField Field)> Fields, bool Open) Keyed(IrObjectType type) =>
        ([.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))], type.Open);
}
