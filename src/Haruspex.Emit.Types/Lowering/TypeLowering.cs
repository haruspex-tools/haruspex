using System.Collections.Immutable;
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
    /// <summary>The same lowering for JSON a caller sends as a parameter's inferred content (<c>sent</c>).</summary>
    public TypeLowering Sending => sent ? this : field ??= new TypeLowering(types, graph, nameOf, sent: true);

    /// <summary>The type of a value of <paramref name="type"/> that is not null, as <paramref name="encoding"/> delivers it.</summary>
    public TypeExpression Type(IrType type, IrEncoding encoding) => Type(type, encoding, []);

    /// <summary>The type of <paramref name="type"/> inside a variant of a union where the objects <paramref name="seen"/> are being told apart (<see cref="Apart"/>).</summary>
    private TypeExpression Type(IrType type, IrEncoding encoding, ImmutableHashSet<string> seen) => type switch
    {
        IrScalar scalar => Scalar(scalar, encoding),
        IrArray array => new ArrayOf(Unions.Nullable(Type(array.Items, encoding, seen), array.ItemsNullable)),
        IrTuple tuple => new TupleOf([.. tuple.Items.Select(e => Unions.Nullable(Type(e.Type, encoding, seen), e.Nullable))]),
        IrRecord record => RecordOf(Unions.Nullable(Type(record.Values, encoding, seen), record.ValuesNullable)),
        IrUnion union => Variants(union, [], encoding, seen),
        IrRef reference => new Reference(nameOf(reference.Name)),
        IrImport import => new Reference(import.Name),

        // What the text holds is JSON, even in a rowset. Its type stays string, since that is what arrives, so the note names the
        // type of what it parses to.
        IrJsonText { Content: { } content } => new Noted(Unions.String, $"JSON text, which parses to {Printing.TypesPrinter.Inline(Type(content, IrEncoding.Json, seen))}."),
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
    private TypeExpression Variants(IrUnion union, List<IrType> outer, IrEncoding encoding, ImmutableHashSet<string> seen)
    {
        var limit = sent ? IrTextLimit.Of(union) : null;
        return Unions.Of(union.Variants.SelectMany<IrType, TypeExpression>((v, i) => (v, limit) switch
        {
            // A boolean the procedure reads as text of four characters is true alone, and of fewer none, as the Zod module has it.
            (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(true) => [],
            (IrScalar { Kind: IrScalarKind.Boolean }, { }) when !limit.Keeps(false) => [new Keyword("true")],
            _ => [Apart(v, [.. union.Variants.Where((_, j) => j != i), .. outer], encoding, seen) ?? Type(v, encoding, seen)],
        }));
    }

    /// <summary>
    /// <paramref name="mine"/>'s type with every key only <paramref name="others"/> have at the same place as
    /// <c>key?: undefined</c>, at any depth, or null when there is none. It follows the Zod emitter's rule
    /// (<c>TypeLowering.Apart</c> there), a cycle of recursive types gone into once (<paramref name="seen"/>) and the keys refused
    /// at its next object too. A variant it changes is written out in full, since an intersection with the type it changes isn't the
    /// same type (<c>A &amp; { k?: undefined }</c> is another to the compiler), but for a field whose union comes back to the type,
    /// which would be written out in itself without end (<see cref="ComesBack"/>).
    /// </summary>
    private TypeExpression? Apart(IrType mine, List<IrType> others, IrEncoding encoding, ImmutableHashSet<string> seen)
    {
        others = [.. others.SelectMany(Flat).Distinct()];
        switch (mine)
        {
            case IrUnion union:
            {
                // What its own variants already tell apart adds nothing, as in the Zod emitter.
                var own = Flat(union).ToHashSet();
                others = [.. others.Where(o => !own.Contains(o))];
                if (others.Count == 0)
                    return null;
                var told = Variants(union, others, encoding, seen);
                return told == Variants(union, [], encoding, seen) ? null : told;
            }

            case IrRef reference when types.TryGetValue(reference.Name, out var target):
            {
                var objects = others.OfType<IrRef>().Where(r => r.Name != reference.Name && types.ContainsKey(r.Name)).Select(r => Keyed(types[r.Name])).ToList();
                if (objects.Count == 0)
                    return null;
                var within = seen.Any(name => graph.OnOneCycle(name, reference.Name)) ? null : seen.Add(reference.Name);

                var changed = false;
                var properties = new List<TypeProperty>();
                var (fields, _) = Keyed(target);
                foreach (var (key, field) in fields)
                {
                    var theirs = objects.Select(o => o.Fields.FirstOrDefault(f => f.Key == key).Field?.Type).OfType<IrType>().ToList();
                    var told = within is not null && theirs.Count > 0 ? Apart(field.Type, theirs, encoding, within) : null;
                    changed |= told is not null;
                    properties.Add(told is not null ? Field(key, field, told)
                        : ComesBack(reference.Name, field.Type) ? Same(reference.Name, key, field)
                        : Field(key, field, Type(field.Type, encoding, within ?? seen)));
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

    /// <summary>An object's fields by the key a reader by name finds each under (<see cref="IrKeyedRow.Fields"/>), and whether it is open.</summary>
    private static (List<(string Key, IrField Field)> Fields, bool Open) Keyed(IrObjectType type) =>
        ([.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))], type.Open);
}
