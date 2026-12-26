using System.Globalization;
using Haruspex.Collections;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Zod.Model.ZodExpression;

namespace Haruspex.Emit.Zod.Lowering;

/// <summary>
/// Each IR type as a Zod expression, read as its encoding delivers it: the second stage's work on one type. It decides what
/// each fact becomes in Zod; it writes no text.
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
/// <param name="strict">Whether each named type's own schema refuses a key it doesn't list, so that a union needn't close it. Null for none.</param>
internal sealed class TypeLowering(IReadOnlyDictionary<string, IrObjectType> types, IrTypeGraph graph, Func<string, string> schemaOf, bool sent = false, bool declared = false, Func<string, bool>? strict = null)
{
    private readonly IrVariants variants = new(types, graph);

    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, graph, schemaOf, sent: true, strict: strict);

    /// <summary>The same lowering for JSON a caller sends as a parameter's declared content, and no result reads (<c>declared</c>).</summary>
    public TypeLowering Declaring => declared ? this : field ??= new TypeLowering(types, graph, schemaOf, declared: true, strict: strict);

    /// <summary>The schema of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public ZodExpression Type(IrType type, IrEncoding encoding) => Type(type, encoding, variants.Of(type));

    /// <summary>The schema of <paramref name="type"/>, refusing what <paramref name="refusal"/> says, which tells the variants of a union apart (<see cref="IrVariants"/>).</summary>
    private ZodExpression Type(IrType type, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead>? reads = null) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => Array(array, Type(array.Items, encoding, refusal?.Child(0))),
        IrTuple tuple => Z("tuple", new ArrayLiteral([.. tuple.Items.Select((e, i) => Nullable(Type(e.Type, encoding, refusal?.Child(i)), e.Nullable, e.Type))])),
        IrRecord record => Z("record", Z("string"), Nullable(Type(record.Values, encoding, refusal?.Child(0)), record.ValuesNullable, record.Values)),
        IrUnion union => Variants(union, encoding, refusal, reads ?? []),
        IrRef reference => refusal is null ? Reference(reference) : Refusing(reference, refusal, encoding),
        IrImport import => new Name(import.Name),

        // What the text holds is JSON, even in a rowset.
        IrJsonText { Content: { } content } => new Noted(new JsonText(Type(content, IrEncoding.Json, refusal?.Child(0)), Recursive(content)), new ZodNote("A string holding JSON, checked against the schema inside.")),
        IrJsonText => new Noted(Z("string"), new ZodNote("A string holding JSON.")),

        // z.json() accepts every value JSON.parse gives and nothing else (observed in the pinned Zod: ZodObservationTests).
        IrAnyJson { ObjectOrArray: true } json => new Noted(Z("union", new ArrayLiteral([Z("record", Z("string"), Z("json")), Z("array", Z("json"))])), new ZodNote(IrFieldText.AnyJson(json, sent))),
        IrAnyJson json => new Noted(Z("json"), new ZodNote(IrFieldText.AnyJson(json, sent))),
        IrUnknownType unknown => new Noted(Z("unknown"), new ZodNote($"Not known ({IrWireNames.Of(unknown.Reason)}); the IR's unknowns say why.")),
    };

    /// <summary>Whether <paramref name="content"/> reaches a type on a cycle, so that JSON text holding it is written with its function's type (<see cref="JsonText"/>).</summary>
    private bool Recursive(IrType content) => IrTypeTree.References(content).Any(graph.IsRecursive);

    /// <summary>
    /// A field's schema. Presence and nullability are separate: a key that is left out when null is <c>.optional()</c>
    /// (never null), a key that is kept as null is <c>.nullable()</c> (never absent), and a key that may be left out whatever its
    /// value, in a document combining two databases, is <c>.optional()</c> and <c>.nullable()</c> as well when it may be null.
    /// </summary>
    public ZodExpression Field(IrField field, IrEncoding encoding) => Field(field, Type(field.Type, encoding, variants.Of(field.Type), field.Reads));

    /// <summary>A field's schema whose value is <paramref name="value"/>, with the field's presence and nullability.</summary>
    private static ZodExpression Field(IrField field, ZodExpression value)
    {
        return field.Presence switch
        {
            IrPresence.OmittedWhenNull when field.Nullable => value.Then("optional"),
            IrPresence.Optional => Nullable(value, field.Nullable, field.Type).Then("optional"),
            _ => Nullable(value, field.Nullable, field.Type),
        };
    }

    /// <summary>The schema a named type is declared under.</summary>
    public Name Reference(IrRef reference) => new(schemaOf(reference.Name));

    /// <summary>
    /// An array, with its items' nullability and its length when the IR knows them (<c>json_array</c> and the aggregates; an
    /// array FOR JSON builds has neither).
    /// </summary>
    private static ZodExpression Array(IrArray array, ZodExpression items)
    {
        var code = Z("array", Nullable(items, array.ItemsNullable, array.Items));
        if (array.MinItems is { } min)
            code = code.Then("min", new Number(min.ToString(CultureInfo.InvariantCulture)));
        if (array.MaxItems is { } max)
            code = code.Then("max", new Number(max.ToString(CultureInfo.InvariantCulture)));
        return code;
    }

    /// <summary>
    /// A union, without the variants another already accepts (<see cref="Unions"/>). <c>z.union</c> returns the first variant that
    /// accepts a value, and a <c>z.object</c> strips the keys it doesn't know, so each variant also rejects, at every depth, the keys only
    /// the other variants' objects have at the same place (<see cref="IrVariants"/>). An object takes the variant whose keys it has, and
    /// keeps them all. Keys no variant knows are still stripped (or refused, for strict objects), as everywhere else.
    /// </summary>
    private ZodExpression Variants(IrUnion union, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead> reads)
    {
        var limit = sent ? IrTextLimit.Of(union, reads) : null;
        return Unions.Of(SupersetsFirst(union.Variants).SelectMany(i => Fitting(union.Variants[i], limit, Type(union.Variants[i], encoding, refusal?.Child(i)), encoding)));
    }

    /// <summary>
    /// A variant of a union in JSON a caller sends, as what the procedure's reads keep of it (<see cref="IrTextLimit"/>): a number that a type it is
    /// read as holds, or whose text fits the text it is read as; and of the booleans both, or only <c>true</c> where <c>false</c> is a
    /// character too long, or none where that text has fewer than four.
    /// </summary>
    private IEnumerable<ZodExpression> Fitting(IrType variant, IrTextLimit? limit, ZodExpression schema, IrEncoding encoding) => (variant, limit) switch
    {
        (IrScalar { Kind: IrScalarKind.Number }, { CutsANumber: true }) => [.. limit.Numbers.Select(n => Scalar(n, encoding)), Facets.TextAtMost(schema, limit)],
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(true) => [],
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => [Z("literal", new ZodExpression.Boolean(true))],
        _ => [schema],
    };

    /// <summary>
    /// A named object refusing what <paramref name="refusal"/> says, <c>TSchema.extend({ k: z.never().optional() })</c>, with each field that
    /// refuses more than its type does written again, and <c>.strict()</c> where it refuses every key its type doesn't list. Either
    /// is a schema of its own, so the named one still strips wherever else it is used.
    /// </summary>
    private ZodExpression Refusing(IrRef reference, IrVariantKeys refusal, IrEncoding encoding)
    {
        List<ZodProperty> properties =
        [
            .. refusal.Fields.Where(f => !f.AsDeclared).Select(f => new ZodProperty(f.Key, Field(f.Field, Type(f.Field.Type, encoding, f.Refusal, f.Field.Reads)))),
            .. refusal.Keys.Select(k => new ZodProperty(k, Z("never").Then("optional"))),
        ];
        var schema = properties.Count == 0 ? Reference(reference) : Reference(reference).Then("extend", new ObjectLiteral([.. properties]));
        return refusal.Closed && strict?.Invoke(reference.Name) != true ? schema.Then("strict") : schema;
    }

    /// <summary>
    /// The positions of a union's variants, those of more keys first. <c>z.union</c> returns the first variant that accepts a
    /// value, and a <c>z.object</c> strips the keys it doesn't know, so an object variant whose keys are a subset of another's
    /// would accept the other's values and drop their extra keys. A rowset's columns are always all there, so a row only fits
    /// a variant whose keys it has, and putting more keys first makes the one it takes its own. An array of objects is ordered
    /// by its objects. Equal counts keep the IR's order.
    /// </summary>
    private IEnumerable<int> SupersetsFirst(EquatableArray<IrType> variants) =>
        Enumerable.Range(0, variants.Count).OrderByDescending(i => KeyCount(variants[i])).ThenBy(i => i);

    private int KeyCount(IrType type) => type switch
    {
        IrRef reference when types.TryGetValue(reference.Name, out var target) => target.Fields.Count,
        IrArray array => KeyCount(array.Items),
        _ => 0,
    };

    /// <summary>A value that may be null; <c>z.unknown()</c> already accepts null.</summary>
    private static ZodExpression Nullable(ZodExpression value, bool nullable, IrType type) =>
        nullable && type is not IrUnknownType ? value.Then("nullable") : value;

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
    /// seconds always, a fraction of exactly the type's scale, left out when zero, and a zero offset as <c>Z</c>. Zod's ISO checks
    /// alone would accept forms the server never writes, a missing second, or an offset on a type that has none. A type the IR
    /// doesn't spell (a declared result's) keeps the kind's ISO check. A uniqueidentifier is <c>z.guid()</c>, not <c>z.uuid()</c>, because its value need not
    /// be an RFC 9562 UUID.
    /// </para>
    /// <para>
    /// In a rowset, the mssql driver returns dates and times as <c>Date</c> and <c>bigint</c> as a string, because a
    /// JavaScript number cannot hold every 64-bit value. A binary value is a Node <c>Buffer</c> in a rowset and base64 text in
    /// JSON (<see cref="Facets.Bytes"/>).
    /// </para>
    /// </remarks>
    private ZodExpression Scalar(IrScalar scalar, IrEncoding encoding)
    {
        var json = encoding == IrEncoding.Json;
        return scalar.Kind switch
        {
            IrScalarKind.String => Facets.String(scalar, sent),
            IrScalarKind.Boolean => Z("boolean"),
            IrScalarKind.Uuid => Z("guid"),
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime when !json => Z("date"),
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime when DateTimes.Written(scalar) is { } written => written,
            IrScalarKind.Date => Iso("date"),
            IrScalarKind.Time => Iso("time"),
            IrScalarKind.Datetime => scalar.Format switch
            {
                IrFormat.Local => Iso("datetime", new ObjectLiteral([new ZodProperty("local", new ZodExpression.Boolean(true))])),
                IrFormat.Offset => Iso("datetime", new ObjectLiteral([new ZodProperty("offset", new ZodExpression.Boolean(true))])),

                // Without a format the offset is not known, so no format is claimed.
                null => Z("string"),
                _ => throw new ArgumentOutOfRangeException(nameof(scalar), scalar.Format, "A date and time's format is local or offset."),
            },
            IrScalarKind.Number => Facets.Number(scalar, json, sent, declared),
            IrScalarKind.Bytes => Facets.Bytes(scalar, json),
            IrScalarKind.Xml => Xml,
            _ => throw new ArgumentOutOfRangeException(nameof(scalar), scalar.Kind, "A scalar kind outside the IR's closed set."),
        };
    }

    /// <summary>
    /// An XML value, as every encoding hands it over: the text the server serialises it to, branded <c>Xml</c> so that plain text
    /// isn't taken for it. It isn't parsed again: the server guarantees it is well formed, and a parser would be a dependency.
    /// Why: docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md.
    /// </summary>
    internal static ZodExpression Xml { get; } = new Branded(Z("string"), "Xml");

    /// <summary>One of Zod's ISO 8601 string formats: <c>z.iso.date()</c>.</summary>
    private static Call Iso(string format, params ZodExpression[] arguments) => new(new Name(ZodModule.ZodName + ".iso"), format, [.. arguments]);
}
