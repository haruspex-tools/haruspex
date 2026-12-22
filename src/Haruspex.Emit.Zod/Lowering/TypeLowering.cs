using System.Collections.Immutable;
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
internal sealed class TypeLowering(IReadOnlyDictionary<string, IrObjectType> types, IrTypeGraph graph, Func<string, string> schemaOf, bool sent = false, bool declared = false)
{
    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, graph, schemaOf, sent: true);

    /// <summary>The same lowering for JSON a caller sends as a parameter's declared content, and no result reads (<c>declared</c>).</summary>
    public TypeLowering Declaring => declared ? this : field ??= new TypeLowering(types, graph, schemaOf, declared: true);

    /// <summary>The schema of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public ZodExpression Type(IrType type, IrEncoding encoding) => Type(type, encoding, []);

    /// <summary>The schema of <paramref name="type"/> inside a variant of a union where the objects <paramref name="seen"/> are being told apart (<see cref="Apart"/>).</summary>
    private ZodExpression Type(IrType type, IrEncoding encoding, ImmutableHashSet<string> seen) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => Array(array, Type(array.Items, encoding, seen)),
        IrTuple tuple => Z("tuple", new ArrayLiteral([.. tuple.Items.Select(e => Nullable(Type(e.Type, encoding, seen), e.Nullable, e.Type))])),
        IrRecord record => Z("record", Z("string"), Nullable(Type(record.Values, encoding, seen), record.ValuesNullable, record.Values)),
        IrUnion union => Variants(union, [], encoding, seen),
        IrRef reference => Reference(reference),
        IrImport import => new Name(import.Name),

        // What the text holds is JSON, even in a rowset.
        IrJsonText { Content: { } content } => new Noted(new JsonText(Type(content, IrEncoding.Json, seen), Recursive(content)), new ZodNote("A string holding JSON, checked against the schema inside.")),
        IrJsonText => new Noted(Z("string"), new ZodNote("A string holding JSON.")),

        // z.json() accepts every value JSON.parse gives and nothing else (observed in the pinned Zod: ZodObservationTests).
        IrAnyJson { ObjectOrArray: true } => new Noted(Z("union", new ArrayLiteral([Z("record", Z("string"), Z("json")), Z("array", Z("json"))])), new ZodNote("Any JSON object or array.")),
        IrAnyJson => new Noted(Z("json"), new ZodNote("Any JSON value.")),
        IrUnknownType unknown => new Noted(Z("unknown"), new ZodNote($"Not known ({IrWireNames.Of(unknown.Reason)}); the IR's unknowns say why.")),
    };

    /// <summary>Whether <paramref name="content"/> reaches a type on a cycle, so that JSON text holding it is written with its function's type (<see cref="JsonText"/>).</summary>
    private bool Recursive(IrType content) => IrTypeTree.References(content).Any(graph.IsRecursive);

    /// <summary>
    /// A field's schema. Presence and nullability are separate: a key that is left out when null is <c>.optional()</c>
    /// (never null), a key that is kept as null is <c>.nullable()</c> (never absent), and a key that may be left out whatever its
    /// value, in a document combining two databases, is <c>.optional()</c> and <c>.nullable()</c> as well when it may be null.
    /// </summary>
    public ZodExpression Field(IrField field, IrEncoding encoding) => Field(field, Type(field.Type, encoding));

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
    /// accepts a value, and a <c>z.object</c> strips the keys it doesn't know, so a variant would accept another's object and drop
    /// its keys: a key left out when null is <c>.optional()</c>, so even a variant with more keys accepts an object of fewer, and
    /// no order prevents it. So each variant also rejects, at every depth, the keys only the other variants' objects have at the
    /// same place (<see cref="Apart"/>): two branches with the same top-level keys whose nested <c>FOR JSON</c> lists differ are
    /// told apart by the nested objects' keys. An object takes the variant whose keys it has, and keeps them all. Keys no variant
    /// knows are still stripped (or refused, for strict objects), as everywhere else.
    /// </summary>
    /// <param name="union">The union, its variants in their order.</param>
    /// <param name="outer">Types at the union's place whose keys each variant refuses as well as its siblings': those of the other variants, where the union is nested in one.</param>
    /// <param name="encoding">How the value is delivered.</param>
    /// <param name="seen">The object types being told apart around it (<see cref="Apart"/>).</param>
    private ZodExpression Variants(IrUnion union, List<IrType> outer, IrEncoding encoding, ImmutableHashSet<string> seen)
    {
        var limit = sent ? IrTextLimit.Of(union) : null;
        return Unions.Of(SupersetsFirst(union.Variants).Where(i => limit is null || !Lost(union.Variants[i], limit)).Select(i =>
            Apart(union.Variants[i], [.. union.Variants.Where((_, j) => j != i), .. outer], encoding, seen) ?? Fitting(union.Variants[i], limit, Type(union.Variants[i], encoding, seen))));
    }

    /// <summary>Whether the text a variant is read as keeps no value of it: a boolean read as fewer than four characters.</summary>
    private static bool Lost(IrType variant, IrTextLimit limit) => variant is IrScalar { Kind: IrScalarKind.Boolean } && !limit.Keeps(true);

    /// <summary>
    /// A variant of a union in JSON a caller sends, which the procedure reads as text of at most <paramref name="limit"/>'s length
    /// (<see cref="IrTextLimit"/>): a number whose text fits, and of the booleans only <c>true</c> where <c>false</c> is a character too long.
    /// </summary>
    private static ZodExpression Fitting(IrType variant, IrTextLimit? limit, ZodExpression schema) => (variant, limit) switch
    {
        (IrScalar { Kind: IrScalarKind.Number }, { CutsANumber: true }) => Facets.TextAtMost(schema, limit),
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => Z("literal", new ZodExpression.Boolean(true)),
        _ => schema,
    };

    /// <summary>
    /// <paramref name="mine"/>'s schema refusing every key that only <paramref name="others"/> have at the same place, or null
    /// when it needs to refuse none. At an object it refuses the keys only the others' objects have,
    /// <c>.extend({ k: z.never().optional() })</c>, and goes on into each of its fields with the others' fields of that name; at an
    /// array, into its items with the others' items; at JSON text, into what it holds. A variant of another kind at the same
    /// place has no keys to tell apart. An open object refuses no key, since it may hold any, but its fields are still followed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A union among the others stands for each of its variants, and a union of <paramref name="mine"/> refuses, in each of its
    /// variants, what its siblings and the others have (<see cref="Variants"/>): <c>JSON_QUERY</c> over a <c>CASE</c> of two
    /// subqueries, or a <c>JSON_ARRAY</c> of differing objects, puts a union below a variant's top level.
    /// </para>
    /// <para>
    /// A refusal is written inline, so a cycle of recursive types is gone into once: at another object of a cycle one of whose objects is
    /// being told apart around it (<paramref name="seen"/>), the keys are refused and the fields are followed no further. Following them
    /// would come back to the same question, or to so many that the module's size would grow out of hand. Below that, a nested object of a
    /// recursive variant is told apart only by what its own type's schema refuses, so it can still lose keys: with
    /// <c>{ kids: A[], a? }</c> and <c>{ kids: B[], b? }</c>, a <c>B</c> value where neither it nor its children have a <c>b</c> is
    /// taken by the first, and each grandchild's <c>b</c> is stripped. Writing the whole cycle would need a schema of its own for each
    /// refusing copy, which no fixture or corpus has yet needed.
    /// </para>
    /// </remarks>
    private ZodExpression? Apart(IrType mine, List<IrType> others, IrEncoding encoding, ImmutableHashSet<string> seen)
    {
        others = [.. others.SelectMany(Flat).Distinct()];
        switch (mine)
        {
            case IrUnion union:
            {
                // What its own variants already tell apart adds nothing: two objects of a cycle often hold the same union, and each
                // round it would ask the same again.
                var own = Flat(union).ToHashSet();
                others = [.. others.Where(o => !own.Contains(o))];
                if (others.Count == 0)
                    return null;
                var told = Variants(union, others, encoding, seen);
                return told == Variants(union, [], encoding, seen) ? null : told;
            }

            case IrRef reference when types.TryGetValue(reference.Name, out var target):
            {
                // Rows as the mssql driver keys them: columns without a name under one key, "" (IrKeyedRow, decision 0159).
                var siblings = others.OfType<IrRef>().Select(r => r.Name).Where(name => name != reference.Name && types.ContainsKey(name)).Distinct(StringComparer.Ordinal).ToList();
                if (siblings.Count == 0)
                    return null;
                var objects = siblings.Select(name => Keyed(types[name])).ToList();
                var within = seen.Any(name => graph.OnOneCycle(name, reference.Name)) ? null : seen.Add(reference.Name);

                var properties = new List<ZodProperty>();
                var (keyedFields, _) = Keyed(target);
                foreach (var (key, field) in keyedFields)
                {
                    if (within is null)
                        break;
                    var theirs = objects.Select(o => o.Fields.FirstOrDefault(f => f.Key == key).Field?.Type).OfType<IrType>().ToList();
                    if (theirs.Count > 0 && Apart(field.Type, theirs, encoding, within) is { } refused)
                        properties.Add(new ZodProperty(key, Field(field, refused)));
                }

                if (!target.Open)
                {
                    properties.AddRange(objects.Where(o => !o.Open).SelectMany(o => o.Fields.Select(f => f.Key))
                        .Where(k => !keyedFields.Any(f => f.Key == k)).Distinct(StringComparer.Ordinal)
                        .Select(k => new ZodProperty(k, Z("never").Then("optional"))));
                }

                return properties.Count == 0 ? null : Reference(reference).Then("extend", new ObjectLiteral([.. properties]));
            }

            case IrArray array:
                return Apart(array.Items, [.. others.OfType<IrArray>().Select(a => a.Items)], encoding, seen) is { } items ? Array(array, items) : null;

            case IrJsonText { Content: { } content }:
                return Apart(content, [.. others.OfType<IrJsonText>().Select(t => t.Content).OfType<IrType>()], IrEncoding.Json, seen) is { } held
                    ? new Noted(new JsonText(held, Recursive(content)), new ZodNote("A string holding JSON, checked against the schema inside."))
                    : null;

            default:
                return null;
        }

        static IEnumerable<IrType> Flat(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flat) : [type];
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
    /// written in (<see cref="DateTimes.Written"/>), which the differential tests pinned (the Inference README, "Scalars in JSON"):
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

    /// <summary>An object's fields by the key a reader by name finds each under (<see cref="IrKeyedRow.Fields"/>), and whether it is open.</summary>
    private static (List<(string Key, IrField Field)> Fields, bool Open) Keyed(IrObjectType type) =>
        ([.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))], type.Open);
}
