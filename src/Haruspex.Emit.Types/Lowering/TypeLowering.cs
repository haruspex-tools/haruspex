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
/// <param name="nameOf">The name each named type is referred to by: its own, or that of the shape it shares.</param>
/// <param name="sent">
/// Whether the values are JSON a caller sends as a parameter's inferred content, whose scalars the server reads as the types the
/// procedure gives them: each then says what its type holds, as a parameter does.
/// </param>
internal sealed class TypeLowering(IReadOnlyDictionary<string, IrObjectType> types, Func<string, string> nameOf, bool sent = false)
{
    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, nameOf, sent: true);

    /// <summary>The type of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public TypeExpression Type(IrType type, IrEncoding encoding) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => new ArrayOf(Unions.Nullable(Type(array.Items, encoding), array.ItemsNullable)),
        IrTuple tuple => new TupleOf([.. tuple.Items.Select(e => Unions.Nullable(Type(e.Type, encoding), e.Nullable))]),
        IrRecord record => RecordOf(Unions.Nullable(Type(record.Values, encoding), record.ValuesNullable)),
        IrUnion union => Variants(union, [], encoding, new HashSet<string>(StringComparer.Ordinal)),
        IrRef reference => new Reference(nameOf(reference.Name)),
        IrImport import => new Reference(import.Name),

        // What the text holds is JSON, even in a rowset. Its type stays string, since that is what arrives, so the note names the
        // type of what it parses to.
        IrJsonText { Content: { } content } => new Noted(Unions.String, $"JSON text, which parses to {Printing.TypesPrinter.Inline(Type(content, IrEncoding.Json))}."),
        IrJsonText => new Noted(Unions.String, "JSON text."),
        IrAnyJson { ObjectOrArray: true } => Unions.Of(RecordOf(new JsonValue()), new ArrayOf(new JsonValue())),
        IrAnyJson => new JsonValue(),
        IrUnknownType unknown => new Noted(Unions.Unknown, $"Not known ({IrWireNames.Of(unknown.Reason)}); the IR's unknowns say why."),
    };

    /// <summary>
    /// A field's property. A key left out when null is optional and never null, a key kept as null is nullable and never absent, and
    /// a key that may be left out whatever its value is optional, and nullable as well when it may be null.
    /// </summary>
    public TypeProperty Field(string key, IrField field, IrEncoding encoding) => Field(key, field, Type(field.Type, encoding));

    private static TypeProperty Field(string key, IrField field, TypeExpression value) => field.Presence switch
    {
        IrPresence.OmittedWhenNull when field.Nullable => new TypeProperty(key, value, Optional: true),
        IrPresence.Optional => new TypeProperty(key, Unions.Nullable(value, field.Nullable), Optional: true),
        _ => new TypeProperty(key, Unions.Nullable(value, field.Nullable)),
    };

    /// <summary><c>Record&lt;string, T&gt;</c>.</summary>
    private static Global RecordOf(TypeExpression values) => new(GlobalType.Record, [Unions.String, values]);

    /// <summary>
    /// A union's variants, each with the keys only its siblings and <paramref name="outer"/> have as <c>key?: undefined</c>
    /// (<see cref="Apart"/>). The Zod module's variants refuse those keys, so that each value is taken by its own variant; in a type
    /// they let a reader tell the variants apart by whether a key is there.
    /// </summary>
    private TypeExpression Variants(IrUnion union, IReadOnlyList<IrType> outer, IrEncoding encoding, IReadOnlySet<string> seen) =>
        Unions.Of(union.Variants.Select((v, i) =>
            Apart(v, [.. union.Variants.Where((_, j) => j != i), .. outer], encoding, seen) ?? Type(v, encoding)));

    /// <summary>
    /// <paramref name="mine"/>'s type with every key only <paramref name="others"/> have at the same place as
    /// <c>key?: undefined</c>, at any depth, or null when there is none. It follows the Zod emitter's rule
    /// (<c>TypeLowering.Apart</c> there), a recursive pair once round its cycle and no further. A variant it changes is written out
    /// in full, since an intersection with the type it changes isn't the same type (<c>A &amp; { k?: undefined }</c> is another to
    /// the compiler).
    /// </summary>
    private TypeExpression? Apart(IrType mine, IReadOnlyList<IrType> others, IrEncoding encoding, IReadOnlySet<string> seen)
    {
        others = [.. others.SelectMany(Flat)];
        switch (mine)
        {
            case IrUnion union:
            {
                var told = Variants(union, others, encoding, seen);
                return told == Type(union, encoding) ? null : told;
            }

            case IrRef reference when types.TryGetValue(reference.Name, out var target):
            {
                var objects = others.OfType<IrRef>().Where(r => r.Name != reference.Name && types.ContainsKey(r.Name)).Select(r => Keyed(types[r.Name])).ToList();
                var pair = string.Join("|", [reference.Name, .. others.OfType<IrRef>().Select(r => r.Name).Order(StringComparer.Ordinal)]);
                if (objects.Count == 0 || seen.Contains(pair))
                    return null;
                var within = new HashSet<string>(seen, StringComparer.Ordinal) { pair };

                var changed = false;
                var properties = new List<TypeProperty>();
                var (fields, _) = Keyed(target);
                foreach (var (key, field) in fields)
                {
                    var theirs = objects.Select(o => o.Fields.FirstOrDefault(f => f.Key == key).Field?.Type).OfType<IrType>().ToList();
                    var told = theirs.Count > 0 ? Apart(field.Type, theirs, encoding, within) : null;
                    changed |= told is not null;
                    properties.Add(told is null ? Field(key, field, encoding) : Field(key, field, told));
                }

                if (!target.Open)
                {
                    var refused = objects.Where(o => !o.Open).SelectMany(o => o.Fields.Select(f => f.Key))
                        .Where(k => !fields.Any(f => f.Key == k)).Distinct(StringComparer.Ordinal).ToList();
                    changed |= refused.Count > 0;
                    properties.AddRange(refused.Select(k => new TypeProperty(k, new Keyword("undefined"), Optional: true)));
                }

                return changed ? new ObjectOf([.. properties], target.Open) : null;
            }

            case IrArray array:
                return Apart(array.Items, [.. others.OfType<IrArray>().Select(a => a.Items)], encoding, seen) is { } items
                    ? new ArrayOf(Unions.Nullable(items, array.ItemsNullable))
                    : null;

            // JSON text is a string whatever it holds, so there is nothing to tell apart in its type.
            default:
                return null;
        }

        static IEnumerable<IrType> Flat(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flat) : [type];
    }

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
        if (scalar.Facets?.Values is not { Match: IrValueMatch.Exact } set || !set.Items.All(i => i.IsString == strings))
            return null;
        return set.Items.Count == 0
            ? new Keyword("never")
            : Unions.Of(set.Items.Select(i => strings || text ? (TypeExpression)new Text(i.Text) : new Number(i.Text)));
    }

    /// <summary>An object's fields by the key a reader by name finds each under (<see cref="IrKeyedRow.Fields"/>), and whether it is open.</summary>
    private static (List<(string Key, IrField Field)> Fields, bool Open) Keyed(IrObjectType type) =>
        ([.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))], type.Open);
}
