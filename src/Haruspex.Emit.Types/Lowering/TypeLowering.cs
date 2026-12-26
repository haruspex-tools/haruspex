using Haruspex.Collections;
using Haruspex.Emit.Types.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Types.Model.TypeExpression;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>
/// Each IR type as a TypeScript type, read as its encoding delivers it: the type the Zod module's schema of the same value infers
/// (<c>EmitCheckTests</c> compiles the two against each other), with a note for what the type can't say
/// (<see cref="ScalarNotes"/>).
/// </summary>
/// <param name="types">The document's named types.</param>
/// <param name="graph">Which of them lie on one cycle.</param>
/// <param name="nameOf">The name each named type is referred to by: its own, or that of the shape it shares.</param>
/// <param name="sent">
/// Whether the values are JSON a caller sends as a parameter's inferred content, whose scalars the server reads as the types the
/// procedure gives them: each then says what its type holds, as a parameter does.
/// </param>
internal sealed class TypeLowering(IReadOnlyDictionary<string, IrObjectType> types, IrTypeGraph graph, Func<string, string> nameOf, bool sent = false)
{
    private readonly IrVariants variants = new(types, graph, checks: false);

    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, graph, nameOf, sent: true);

    /// <summary>The type of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public TypeExpression Type(IrType type, IrEncoding encoding) => Type(type, encoding, variants.Of(type));

    /// <summary>The type of <paramref name="type"/> with the keys <paramref name="refusal"/> says it lacks, which tell the variants of a union apart (<see cref="IrVariants"/>).</summary>
    private TypeExpression Type(IrType type, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead>? reads = null) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => new ArrayOf(Unions.Nullable(Type(array.Items, encoding, refusal?.Child(0)), array.ItemsNullable)),
        IrTuple tuple => new TupleOf([.. tuple.Items.Select((e, i) => Unions.Nullable(Type(e.Type, encoding, refusal?.Child(i)), e.Nullable))]),
        IrRecord record => RecordOf(Unions.Nullable(Type(record.Values, encoding, refusal?.Child(0)), record.ValuesNullable)),
        IrUnion union => Variants(union, encoding, refusal, reads ?? []),
        IrRef reference => refusal is null ? new Reference(nameOf(reference.Name)) : Refusing(reference, refusal, encoding),
        IrImport import => new Reference(import.Name),

        // What the text holds is JSON, even in a rowset. Its type stays string, since that is what arrives, so the note names the
        // type of what it parses to.
        IrJsonText { Content: { } content } => new Noted(Unions.String, $"JSON text, which parses to {Printing.TypesPrinter.Inline(Type(content, IrEncoding.Json, refusal?.Child(0)))}."),
        IrJsonText => new Noted(Unions.String, "JSON text."),
        IrAnyJson json when sent => new Noted(AnyJson(json), IrFieldText.NotSaidByTheReads),
        IrAnyJson json => AnyJson(json),
        IrUnknownType unknown => new Noted(Unions.Unknown, $"Not known ({IrWireNames.Of(unknown.Reason)}); the IR's unknowns say why."),
    };

    /// <summary>
    /// A field's property. A key left out when null is optional and never null, a key kept as null is nullable and never absent, and
    /// a key that may be left out whatever its value is optional, and nullable as well when it may be null.
    /// </summary>
    public TypeProperty Field(string key, IrField field, IrEncoding encoding) => Field(key, field, Type(field.Type, encoding, variants.Of(field.Type), field.Reads));

    private static TypeProperty Field(string key, IrField field, TypeExpression value) => field.Presence switch
    {
        IrPresence.OmittedWhenNull when field.Nullable => new TypeProperty(key, value, Optional: true),
        IrPresence.Optional => new TypeProperty(key, Unions.Nullable(value, field.Nullable), Optional: true),
        _ => new TypeProperty(key, Unions.Nullable(value, field.Nullable)),
    };

    /// <summary>Any JSON value, or any object or array.</summary>
    private static TypeExpression AnyJson(IrAnyJson json) =>
        json.ObjectOrArray ? Unions.Of(RecordOf(new JsonValue()), new ArrayOf(new JsonValue())) : new JsonValue();

    /// <summary><c>Record&lt;string, T&gt;</c>.</summary>
    private static Global RecordOf(TypeExpression values) => new(GlobalType.Record, [Unions.String, values]);

    /// <summary>
    /// A union's variants, each with the keys only its siblings have as <c>key?: undefined</c> (<see cref="IrVariants"/>). The Zod module's
    /// variants refuse those keys, so that each value is taken by its own variant; in a type they let a reader tell the variants apart by
    /// whether a key is there.
    /// </summary>
    private TypeExpression Variants(IrUnion union, IrEncoding encoding, IrVariantKeys? refusal, EquatableArray<IrKeyRead> reads)
    {
        var limit = sent ? IrTextLimit.Of(union, reads) : null;
        return Unions.Of(union.Variants.SelectMany<IrType, TypeExpression>((v, i) => (v, limit) switch
        {
            // A boolean the procedure reads as text of four characters is true alone, and of fewer none, as the Zod module has it.
            (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(true) => [],
            (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => [new Keyword("true")],
            _ => [Type(v, encoding, refusal?.Child(i))],
        }));
    }

    /// <summary>
    /// A named object's type with every key <paramref name="refusal"/> refuses as <c>key?: undefined</c>. It is written out in full, since an
    /// intersection with the type it changes isn't the same type (<c>A &amp; { k?: undefined }</c> is another to the compiler), but for a
    /// field whose union comes back to the type, which would be written out in itself without end (<see cref="ComesBack"/>).
    /// </summary>
    private ObjectOf Refusing(IrRef reference, IrVariantKeys refusal, IrEncoding encoding) =>
        new(
            [
                .. refusal.Fields.Select(f => f.AsDeclared && ComesBack(reference.Name, f.Field.Type)
                    ? Same(reference.Name, f.Key, f.Field)
                    : Field(f.Key, f.Field, Type(f.Field.Type, encoding, f.Refusal, f.Field.Reads))),
                .. refusal.Keys.Select(k => new TypeProperty(k, new Keyword("undefined"), Optional: true)),
            ],
            types[reference.Name].Open);

    /// <summary>
    /// Whether a union within <paramref name="type"/>, a field's of <paramref name="name"/>, holds two object types or more, one of them
    /// on a cycle with <paramref name="name"/>: its variants are written out, the object with the field among them.
    /// </summary>
    private bool ComesBack(string name, IrType type) =>
        IrTypeTree.Within(type).OfType<IrUnion>().Select(u => IrTypeTree.References(u).ToList())
            .Any(names => names.Count > 1 && names.Any(other => graph.OnOneCycle(name, other)));

    /// <summary>The field as <paramref name="name"/>'s own type has it, its null and <c>undefined</c> with it, so only whether the key may be left out is said again.</summary>
    private TypeProperty Same(string name, string key, IrField field) =>
        new(key, new Member(new Reference(nameOf(name)), key), Optional: field.Presence == IrPresence.Optional || (field.Presence == IrPresence.OmittedWhenNull && field.Nullable));

    /// <summary>A scalar as the caller receives it, or, of JSON sent, as the caller gives it.</summary>
    private TypeExpression Scalar(IrScalar scalar, IrEncoding encoding)
    {
        var json = encoding == IrEncoding.Json;
        var type = scalar.Kind switch
        {
            IrScalarKind.String => Exact(scalar, strings: true) ?? Unions.String,
            IrScalarKind.Uuid or IrScalarKind.Xml => Unions.String,
            IrScalarKind.Boolean => new Keyword("boolean"),
            IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime => json ? Unions.String : new Global(GlobalType.Date, []),
            IrScalarKind.Bytes => json ? Unions.String : new Global(GlobalType.Buffer, []),
            IrScalarKind.Number => Number(scalar, json),
            _ => throw new ArgumentOutOfRangeException(nameof(scalar), scalar.Kind, "A scalar kind outside the IR's closed set."),
        };
        return type.With(type is Keyword ? (sent ? ScalarNotes.Sent(scalar, SentPlace.Json) : ScalarNotes.Read(scalar, json)) : null);
    }

    /// <summary>
    /// A number: its exact values where the double that arrives is the one written, as the Zod emitter decides it
    /// (<c>Facets.Number</c> there), and <c>number</c> otherwise. A rowset's <c>bigint</c> is the text of its digits.
    /// </summary>
    private TypeExpression Number(IrScalar scalar, bool json)
    {
        var exact = scalar.Format switch
        {
            IrFormat.Uint8 or IrFormat.Int16 or IrFormat.Int32 => true,
            IrFormat.Int64 => !json || !sent,
            IrFormat.Decimal => json || scalar.Facets?.Digits is { Precision: <= 15 },
            null => json,
            _ => false,
        };
        var text = scalar.Format == IrFormat.Int64 && !json;
        return (exact ? Exact(scalar, strings: false, text) : null) ?? (text ? Unions.String : Unions.Numeric);
    }

    /// <summary>
    /// A scalar's exact set of values as a union of literals, <c>never</c> for an empty one; null when it has none. A canonical set
    /// isn't exact: the Zod module maps a value to the item it equals, and nothing here does, so the value that arrives may be
    /// another spelling of it, and <c>string</c> with a note is all that is true.
    /// </summary>
    /// <param name="scalar">The scalar.</param>
    /// <param name="strings">Whether the values are strings, or else numbers.</param>
    /// <param name="text">Whether a number arrives as its text.</param>
    private static TypeExpression? Exact(IrScalar scalar, bool strings, bool text = false)
    {
        if (scalar.Facets?.Values is not { Match: IrExactMatch } set || !set.Items.All(i => i.IsString == strings))
            return null;
        return set.Items.Count == 0
            ? new Keyword("never")
            : Unions.Of(set.Items.Select(i => strings || text ? (TypeExpression)new Text(i.Text) : new Number(i.Text)));
    }
}
