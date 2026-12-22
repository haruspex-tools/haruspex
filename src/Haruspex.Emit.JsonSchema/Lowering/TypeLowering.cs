using Haruspex.Collections;
using Haruspex.Emit.JsonSchema.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.JsonSchema.Lowering;

/// <summary>
/// Each IR type as a schema: the second stage's work on one type. It decides what each node becomes in JSON Schema; it writes no
/// text. Named object types are referenced by <c>$ref</c>, so recursion needs nothing more.
/// </summary>
/// <param name="types">The document's named types, whose keys a union's object variants are told apart by.</param>
/// <param name="unknowns">What the document says about each unknown, for the note on its schema.</param>
/// <param name="declared">The claims the config file made, for the note on the field each is at.</param>
/// <param name="documentOf">
/// The document a named type is defined in, relative to the one being written, or null for that one itself; every type is in
/// it when this is null. A document split into modules defines some types in a shared document.
/// </param>
/// <param name="sent">Whether the values are JSON a caller sends as a parameter's inferred content, whose numbers and booleans the procedure may read as text (<see cref="IrTextLimit"/>).</param>
internal sealed class TypeLowering(IReadOnlyDictionary<string, IrObjectType> types, UnknownDetails unknowns, DeclaredClaims declared, Func<string, string?>? documentOf = null, bool sent = false)
{
    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, unknowns, declared, documentOf, sent: true);

    /// <summary>The schema of a value of <paramref name="type"/> that is not null.</summary>
    /// <param name="place">Where the value is, for an unknown's note; null when the type has no place in the IR (built by hand).</param>
    public Schema Type(IrType type, Place? place) => type switch
    {
        IrScalar scalar => Scalars.Of(scalar),
        IrArray array => Array(array, place),
        IrTuple tuple => Tuple(tuple, place),
        IrRecord record => Schema.OfType("object")
            .With(Keyword.AdditionalProperties, new SchemaValue.Nested(Nullable(Type(record.Values, place?.Then(new IrPathValues())), record.ValuesNullableBecause)))
            .Noted(new SchemaNote("An object whose keys are data.")),
        IrUnion union => Union(union, place),
        IrRef reference => Schema.Reference(documentOf?.Invoke(reference.Name), reference.Name),
        IrImport import => Schema.Any.Noted(new SchemaNote(
            $"Declared by the config file to be {import.Name} from {import.From}, an application's schema this document can't refer to, so any value is accepted here.")),
        IrJsonText text => JsonText(text, place),
        // anyOf rather than a list of types, which Ajv's strict mode refuses (allowUnionTypes) and other validators may too.
        IrAnyJson { ObjectOrArray: true } => Schema.Any.With(Keyword.AnyOf, new SchemaValue.List([new SchemaValue.Nested(Schema.OfType("object")), new SchemaValue.Nested(Schema.OfType("array"))]))
            .Noted(new SchemaNote("Any JSON object or array.")),
        IrAnyJson => Schema.Any.Noted(new SchemaNote("Any JSON value.")),
        IrUnknownType unknown => Schema.Any.Noted(unknowns.Note(unknown.Reason, place)),
    };

    /// <summary>
    /// A field's schema. Presence and nullability are separate: a key left out when null is not <c>required</c> and never null,
    /// and a key kept as null is required and may be null. Which keys are required is the object's (<see cref="IsRequired"/>).
    /// </summary>
    public Schema Field(IrField field, Place? place)
    {
        // A field of a row as a reader by name receives it (IrKeyedRow.Fields), so every one has a key.
        var at = place?.Then(new IrPathKey(field.Name ?? IrKeyedRow.Key));
        var value = Type(field.Type, at);
        var schema = field.Presence switch
        {
            IrPresence.OmittedWhenNull => value.Noted(Notes(Origins.Nulls("Left out when null", field.NullableBecause))),
            IrPresence.Optional => Nullable(value, field.NullableBecause).Noted(LeftOut),
            _ => Nullable(value, field.NullableBecause),
        };
        return schema.Noted(declared.At(at));
    }

    /// <summary>
    /// Why a key may be left out whatever its value: the two databases a combined document's types hold against don't agree on
    /// it, or a schema declared for a column's JSON doesn't require it.
    /// </summary>
    /// <remarks>Why, for this field, is its explanation's to say (<see cref="IrFieldText.LeftOutWhateverItsValue"/>).</remarks>
    private static readonly SchemaNote LeftOut = new("May be left out whatever its value.");

    /// <summary>The notes of the claims the config file made at <paramref name="place"/>, such as a procedure's declared results.</summary>
    public IEnumerable<SchemaNote> Declared(Place place) => declared.At(place);

    /// <summary>Whether a field's key is always there: in a rowset, and in JSON when its value is never null.</summary>
    public static bool IsRequired(IrField field) => field.Presence == IrPresence.Always || (field.Presence == IrPresence.OmittedWhenNull && !field.Nullable);

    /// <summary>The schema, accepting null too when there is a reason, which its note gives.</summary>
    public static Schema Nullable(Schema schema, EquatableArray<IrNullReason> reasons) =>
        reasons.Count == 0 ? schema : schema.OrNull().Noted(Notes(Origins.Nulls("May be null", reasons)));

    private static IEnumerable<SchemaNote> Notes(SchemaNote? note) => note is null ? [] : [note];

    /// <summary>An array, with its items' nullability and its length when the IR knows them.</summary>
    private Schema Array(IrArray array, Place? place) =>
        Schema.OfType("array")
            .With(Keyword.Items, new SchemaValue.Nested(Nullable(Type(array.Items, place?.Then(new IrPathItems())), array.ItemsNullableBecause)))
            .With(Keyword.MinItems, array.MinItems)
            .With(Keyword.MaxItems, array.MaxItems);

    /// <summary>
    /// A tuple: every position, each with its own type, and no more (<c>prefixItems</c>, <c>"items": false</c>, and as many
    /// <c>minItems</c>). A tuple of none is the empty array, since <c>prefixItems</c> must list at least one.
    /// </summary>
    private Schema Tuple(IrTuple tuple, Place? place)
    {
        if (tuple.Items.Count == 0)
            return Schema.OfType("array").With(Keyword.MaxItems, 0);
        var positions = tuple.Items.Select((element, i) => new SchemaValue.Nested(Nullable(Type(element.Type, place?.Then(new IrPathIndex(i))), element.NullableBecause)));
        return Schema.OfType("array")
            .With(Keyword.PrefixItems, new SchemaValue.List([.. positions]))
            .With(Keyword.Items, new SchemaValue.Boolean(false))
            .With(Keyword.MinItems, tuple.Items.Count);
    }

    /// <summary>
    /// A union: <c>anyOf</c> its variants, each written once, sharing the union's place. Each variant that is an object (or an
    /// array of one) also refuses the keys only the other variants have, as the Zod emitter's variants do: the IR says a value is
    /// one variant or another, so an object with keys of two is none of them, and in strip mode, where an object allows keys it
    /// doesn't list, only the refusal says so. Keys no variant knows are still allowed (or refused, for strict objects), as
    /// everywhere else.
    /// </summary>
    private Schema Union(IrUnion union, Place? place)
    {
        var keys = union.Variants.Select(ObjectKeys).ToList();
        var limit = sent ? IrTextLimit.Of(union) : null;
        var variants = union.Variants
            .Select((variant, i) => (Variant: variant, Refused: Theirs(keys[i], keys.Where((_, j) => j != i))))
            .Where(v => limit is null || v.Variant is not IrScalar { Kind: IrScalarKind.Boolean } || limit.Keeps(true))
            .Select(v => Refusing(Fitting(v.Variant, limit, Type(v.Variant, place)), v.Variant, v.Refused))
            .Distinct()
            .ToList();
        return variants.Count == 1
            ? variants[0]
            : Schema.Any.With(Keyword.AnyOf, new SchemaValue.List([.. variants.Select(v => new SchemaValue.Nested(v))]));
    }

    /// <summary>
    /// A variant of a union in JSON a caller sends, which the procedure reads as text of at most <paramref name="limit"/>'s length:
    /// of the booleans only <c>true</c> where <c>false</c> is a character too long, and a number with a note. No keyword says how long a
    /// number's text is, and a bound on its value would refuse one that is kept: <c>1e3</c> is three characters (observed).
    /// </summary>
    private static Schema Fitting(IrType variant, IrTextLimit? limit, Schema schema) => (variant, limit) switch
    {
        (IrScalar { Kind: IrScalarKind.Number }, { CutsANumber: true }) => schema.Noted(new SchemaNote(
            $"Read as {limit.Text.Sql ?? "text"}, which doesn't keep a number of more than {limit.Most} characters whole; that isn't checked here.")),
        (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => schema.With(Keyword.Enum, new SchemaValue.List([new SchemaValue.Boolean(true)])),
        _ => schema,
    };

    /// <summary>The keys the other variants have that <paramref name="mine"/> lacks, in their order; none for a variant that isn't an object.</summary>
    private static List<string> Theirs(List<string>? mine, IEnumerable<List<string>?> others) =>
        mine is null
            ? []
            : [.. others.OfType<List<string>>().SelectMany(k => k).Where(k => !mine.Contains(k, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal)];

    /// <summary>The variant's schema, its object refusing <paramref name="keys"/>: beside its <c>$ref</c>, or its items'.</summary>
    private static Schema Refusing(Schema schema, IrType variant, List<string> keys)
    {
        if (keys.Count == 0)
            return schema;
        // The type beside the properties is what the reference says already; a validator in strict mode (Ajv's) wants keywords
        // of objects to say they apply to one.
        var refused = new SchemaValue.Properties([.. keys.Select(k => new SchemaProperty(k, Schema.Never))]);
        Schema Refuse(Schema target) => target.With(Keyword.Type, new SchemaValue.Text("object")).With(Keyword.Properties, refused);
        return variant switch
        {
            IrRef => Refuse(schema),
            IrArray { Items: IrRef } when schema.Keywords[Keyword.Items] is SchemaValue.Nested items =>
                schema.With(Keyword.Items, new SchemaValue.Nested(Refuse(items.Schema))),
            _ => throw new InvalidOperationException("Only an object, or an array of one, has keys to refuse."),
        };
    }

    /// <summary>The keys of a variant that is an object, or a plain array of one; null for any other.</summary>
    private List<string>? ObjectKeys(IrType type) => type switch
    {
        IrRef reference when types.TryGetValue(reference.Name, out var target) => [.. IrKeyedRow.Fields(target).Select(f => f.Name ?? IrKeyedRow.Key)],
        IrArray { Items: IrRef reference, MinItems: null, MaxItems: null, ItemsNullable: false } => ObjectKeys(reference),
        _ => null,
    };

    /// <summary>
    /// JSON text: a string, <c>contentMediaType</c> JSON, and <c>contentSchema</c> what it parses to when that is known. The
    /// content schema is an annotation (draft 2020-12, "A Vocabulary for the Contents of String-Encoded Data"), so a note says it
    /// is checked only when a validator is asked to.
    /// </summary>
    private Schema JsonText(IrJsonText text, Place? place)
    {
        var schema = Schema.OfType("string").With(Keyword.ContentMediaType, new SchemaValue.Text("application/json"));
        return text.Content is { } content
            ? schema.With(Keyword.ContentSchema, new SchemaValue.Nested(Type(content, place?.Then(new IrPathJson()))))
                .Noted(new SchemaNote("A string holding JSON, which contentSchema describes.", JsonSchemaCaveat.ContentSchemas))
            : schema.Noted(new SchemaNote("A string holding JSON."));
    }
}
