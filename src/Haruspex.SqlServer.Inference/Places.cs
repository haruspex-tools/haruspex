using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Changes the places that what a relation or a value holds names, and nothing else of it: reasons, unknowns, pieces of text, facts' sources and the text of messages. What names none is given back as it is.
/// </summary>
/// <remarks>
/// <c>SharedReadingTests</c> lists every member of these types that is a place or a string, says which may name a place, and lists every member that holds one of those types, so that a new one is decided here.
/// </remarks>
/// <param name="place">The place for a place.</param>
/// <param name="written">The same for a place written as text, <c>file:line:column</c>, which may be another name instead.</param>
/// <param name="text">The text for a message, which may name places among its words.</param>
/// <param name="met">Is given each field of a JSON object, changed.</param>
internal sealed class Places(Func<SourceLocation, SourceLocation> place, Func<string, string> written, Func<string, string> text, Action<FieldShape>? met = null)
{
    /// <summary>Changes none.</summary>
    public static Places AsTheyAre(Action<FieldShape>? met = null) => new(p => p, t => t, t => t, met);

    /// <summary>A call's arguments, in the order of their names, so that two calls meet the same places in the same order.</summary>
    public EquatableMap<LocalName, Value> Of(EquatableMap<LocalName, Value> arguments) =>
        [.. arguments.OrderBy(a => a.Key.Text, StringComparer.Ordinal).Select(a => KeyValuePair.Create(a.Key, Of(a.Value)))];

    public LocalRelationValues Of(LocalRelationValues rows) => rows with
    {
        Values = rows.Values is { } values ? Each(values, Of) : null,
        Why = rows.Why is { } why ? Of(why) : null,
        MaskedBy = rows.MaskedBy is { } masked ? text(masked) : null,
        AsPlain = rows.AsPlain is { } plain ? Of(plain) : null,
        From = rows.From is { } from ? Each(from, f => Each(f, Of)) : null,
    };

    public Value Of(Value value) => value.WithPlaces(
        Of(value.Shape.Stated()),
        Reasons(value.NullableBecause),
        value.JsonWhy is { } why ? Of(why) : null,
        value.Pieces is { } pieces ? Pieces(pieces) : null,
        value.MaskedBy is { } masked ? text(masked) : null,
        Of(value.ComputedAgain),
        Of(value.Differs),
        value.Copied is { } copied ? Of(copied) : null,
        Reasons(value.ListConverted));

    /// <summary>A warning a reading gave.</summary>
    public Diagnostic Of(Diagnostic warning) => warning with { At = warning.At is SourceLocation at ? place(at) : warning.At, Message = text(warning.Message) };

    /// <summary>An unknown a reading recorded (<see cref="AssignedUnknowns"/>).</summary>
    public (string Place, IrUnknownReason Reason, string Detail) Of((string Place, IrUnknownReason Reason, string Detail) unknown) =>
        (written(unknown.Place), unknown.Reason, text(unknown.Detail));

    private ComputedAgain? Of(ComputedAgain? again) =>
        again is null ? null : again with { Call = text(again.Call), At = place(again.At), Reaches = again.Reaches is { } reaches ? text(reaches) : null };

    private Shape Of(Shape shape) => shape switch
    {
        UnknownShape unknown => Of(unknown),
        OpaqueShape opaque => new OpaqueShape(Of(opaque.Why)),
        NeverShape never => new NeverShape(place(never.At)),
        ScalarShape scalar => Of(scalar),
        JsonTextShape json => json with { Content = json.Content is { } content ? Of(content) : null, Text = json.Text is { } type ? Of(type) : null },
        ArrayShape array => array with { Items = Of(array.Items), ItemsNullableBecause = Reasons(array.ItemsNullableBecause) },
        TupleShape tuple => tuple with { Items = Each(tuple.Items, i => i with { Type = Of(i.Type), NullableBecause = Reasons(i.NullableBecause) }) },
        RecordShape record => record with { Values = Of(record.Values), ValuesNullableBecause = Reasons(record.ValuesNullableBecause) },
        UnionShape union => union with { Variants = Each(union.Variants, Of) },
        ObjectShape obj => Of(obj),
        TableRowShape row => row with { Row = Of(row.Row) },
        AnyJsonShape or RecursiveShape => shape,
    };

    private UnknownShape Of(UnknownShape unknown) => unknown with { Detail = text(unknown.Detail), At = place(unknown.At) };

    private ScalarShape Of(ScalarShape scalar) =>
        scalar.Type.Facets is { } facets ? scalar.WithFacets(Of(facets)) : scalar;

    private ObjectShape Of(ObjectShape obj) => obj with
    {
        Fields = Each(obj.Fields, Of),
    };

    private FieldShape Of(FieldShape field)
    {
        var changed = field with
        {
            Type = Of(field.Type),
            NullableBecause = Reasons(field.NullableBecause),
            From = Each(field.From, Of),
            LetThrough = Reasons(field.LetThrough),
            Reads = Each(field.Reads, r => r with { Type = r.Type is { } type ? Of(type) : null }),
            LeftOutBecause = field.LeftOutBecause is { } because ? text(because) : null,
        };
        met?.Invoke(changed);
        return changed;
    }

    private IrScalar Of(IrScalar type) => type.Facets is { } facets ? type with { Facets = Of(facets) } : type;

    private IrFacets Of(IrFacets facets) => facets with
    {
        Length = facets.Length is { } length ? length with { From = Of(length.From) } : null,
        MinLength = facets.MinLength is { } least ? least with { From = Of(least.From) } : null,
        Digits = facets.Digits is { } digits ? digits with { From = Of(digits.From) } : null,
        Min = facets.Min is { } min ? min with { From = Of(min.From) } : null,
        Max = facets.Max is { } max ? max with { From = Of(max.From) } : null,
        Values = facets.Values is { } values ? values with { From = Each(values.From, Of) } : null,
        Whole = facets.Whole is { } whole ? whole with { From = Of(whole.From) } : null,
        Step = facets.Step is { } step ? step with { From = Of(step.From) } : null,
    };

    private IrFactSource Of(IrFactSource source) => source with { Ref = written(source.Ref) };

    private IrSourceColumn Of(IrSourceColumn column) => column with { At = written(column.At) };

    private IrNullReason Of(IrNullReason reason) => reason with { At = written(reason.At), Detail = reason.Detail is { } detail ? text(detail) : null };

    private EquatableArray<IrNullReason> Reasons(EquatableArray<IrNullReason> reasons) => Each(reasons, Of);

    private EquatableArray<TextPiece> Pieces(EquatableArray<TextPiece> pieces) => Each(pieces, Of);

    private TextPiece Of(TextPiece piece) => piece switch
    {
        LiteralPiece literal => literal with { At = place(literal.At) },
        NumberPiece number => number with { Number = Of(number.Number), Text = Of(number.Text) },
        JsonPiece json => new JsonPiece(Of(json.Content)),
        SafeTextPiece safe => safe with { String = Of(safe.String), At = place(safe.At) },
        OpaquePiece opaque => opaque with { What = text(opaque.What), At = place(opaque.At) },
        ListPiece list => new ListPiece(Pieces(list.Item), Pieces(list.Separator)),
        JoinedPiece joined => new JoinedPiece(Pieces(joined.Separator), Each(joined.Items, i => new JoinedPiece.Item(Pieces(i.Pieces), Reasons(i.AbsentBecause)))),
        CutPiece cut => cut with { Pieces = Pieces(cut.Pieces) },
        EitherPiece either => new EitherPiece(Each(either.Alternatives, Pieces)),
    };

    private static EquatableArray<T> Each<T>(EquatableArray<T> items, Func<T, T> change) => items.Count == 0 ? items : [.. items.Select(change)];
}
