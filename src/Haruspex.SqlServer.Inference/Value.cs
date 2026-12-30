using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The inferred type of an expression: an abstract value, which describes every value the expression can have. It is the
/// product of one lattice per fact (<c>Lattice/</c>), joined fact by fact in <see cref="Join"/>; the guide's chapter
/// <c>docs/internals/05-values-as-a-lattice.md</c> explains the idea.
/// </summary>
/// <param name="Shape">
/// Its shape when not null. An <see cref="UnknownShape"/> only where nothing is known of the value, which then may be null for being
/// unknown and isn't JSON; an <see cref="OpaqueShape"/> where its shape isn't known but either of those is.
/// </param>
/// <param name="NullableBecause">Why it can be null; empty when it is proved non-null (<see cref="NullReasons"/>).</param>
/// <param name="IsLiveJson">
/// Whether it is JSON that <c>FOR JSON</c> and the JSON constructors embed as JSON rather than escaping as a string:
/// the output of a <c>FOR JSON</c> subquery with its array wrapper, of a constructor (<c>json_object</c>, <c>json_array</c>,
/// <c>json_arrayagg</c>, <c>json_objectagg</c>), a value of the <c>json</c> type, <c>json_query</c> over any of them,
/// or a scalar subquery returning one. <see cref="Shape"/> is then the JSON's shape.
/// </param>
/// <param name="JsonWhy">
/// For a string read from a place that holds JSON built here on some writes but may hold other text (<see cref="JsonSlot"/>), why
/// its JSON's shape is not known, naming the write: what <c>json_query</c> over it reports. Null otherwise. It is a witness:
/// <c>json_query</c> over such a string is unknown with or without it, and it only names the reason.
/// </param>
/// <remarks>
/// <para>
/// JSON text whose shape is known (a <c>FOR JSON</c> subquery without its array wrapper, a call of a function returning
/// JSON) has a <see cref="JsonTextShape"/> with its content, which <c>json_query</c> makes live again.
/// </para>
/// <para>
/// <b>Facts dropped by default.</b> <see cref="Digits"/> is a claim that an operation can make false: the digits of
/// <c>1</c> are not those of <c>-1</c> or of <c>@x + 1</c>. So it does not survive an operation unless the operation's rule
/// passes it on. A value made with <c>with</c> has <see cref="IntDigits.Unknown"/> digits, the top, unless the
/// <c>with</c> sets them (the copy constructor below leaves them out, and C# runs it for every <c>with</c>); and a value built
/// new has them too unless its rule states them. A rule that forgets claims less, never something false. <see cref="Pieces"/>
/// are dropped the same way, since an operation that changes a string's text must not keep them. The other facts
/// are kept by <c>with</c>: the shape, the reasons and whether it is live JSON are what <c>with</c> is used to change, and
/// the JSON's why is a witness. So is <see cref="MaskedBy"/>, which no rule may drop.
/// </para>
/// </remarks>
internal sealed record Value(Shape Shape, EquatableArray<IrNullReason> NullableBecause, bool IsLiveJson = false, UnknownShape? JsonWhy = null)
{
    /// <summary>The shape as it was given, an unknown one as its <see cref="UnknownShape"/>.</summary>
    private readonly Shape stated = Shape.Stated();

    /// <summary>
    /// The shape, read with the rest of the value: however a value was made, one of unknown shape that is JSON, or that lacks the
    /// reason <see cref="IrNullRule.Unknown"/>, gives an <see cref="OpaqueShape"/>. So a rule that hands back an operand because its
    /// shape is an <see cref="UnknownShape"/> never claims anything of its own result.
    /// </summary>
    public Shape Shape
    {
        get => stated is UnknownShape why && (IsLiveJson || !NullableBecause.Any(r => r.Rule == IrNullRule.Unknown)) ? new OpaqueShape(why) : stated;
        init => stated = value.Stated();
    }

    /// <summary>Why the shape isn't known, whatever else is known of the value; null when it is.</summary>
    public UnknownShape? Why => stated as UnknownShape;

    /// <summary>
    /// Whether it is surely no JSON to SQL Server, so that a writer of JSON escapes it as a string or writes a number. A value of known
    /// shape that isn't live JSON is so; one of unknown shape only where a rule said (<see cref="UnknownShape.IsNeverRaw"/>).
    /// </summary>
    public bool IsNeverRaw => !IsLiveJson && Why is not { IsNeverRaw: false };

    /// <summary>Whether it is surely a JSON document or NULL, of a type SQL Server takes for JSON (<see cref="UnknownShape.IsSurelyJson"/>).</summary>
    public bool IsSurelyJson => IsLiveJson || Why is { IsSurelyJson: true };

    /// <summary>
    /// The value with what is known of whether it may be written into JSON as it is, where its shape isn't known; any other value as it is.
    /// </summary>
    public Value Marked(bool neverRaw, bool surelyJson) => IsLiveJson || Why is not { } why || (why.IsNeverRaw == neverRaw && why.IsSurelyJson == surelyJson)
        ? this
        : this with { Shape = why with { IsNeverRaw = neverRaw, IsSurelyJson = surelyJson }, Digits = Digits, Pieces = Pieces };

    /// <summary>
    /// The value a place holds that takes one of <paramref name="parts"/>: marked only as every one of them is (<see cref="Marked"/>).
    /// </summary>
    public Value MarkedAsEach(IReadOnlyCollection<Value> parts) => Marked(parts.All(p => p.IsNeverRaw), parts.All(p => p.IsSurelyJson));

    /// <summary>
    /// The value as an operand of an expression: one of a type haruspex doesn't model is only unknown there, for its own reason,
    /// since no rule says what an expression makes of it. JSON of unknown content is still JSON, which each rule reads or refuses.
    /// </summary>
    public Value AsOperand() => Shape is OpaqueShape opaque && !IsLiveJson
        ? this with { NullableBecause = WithUnknown(NullableBecause, opaque.Why), Digits = Digits }
        : this;

    /// <summary>The copy <c>with</c> starts from: every fact but <see cref="Digits"/> and <see cref="Pieces"/>, which it drops to the top.</summary>
    private Value(Value original)
    {
        stated = original.stated;
        NullableBecause = original.NullableBecause;
        IsLiveJson = original.IsLiveJson;
        JsonWhy = original.JsonWhy;
        MaskedBy = original.MaskedBy;
        ComputedAgain = original.ComputedAgain;
        Copied = original.Copied;
        Differs = original.Differs;
        ListConverted = original.ListConverted;
        IsGraphId = original.IsGraphId;
        IsLongJson = original.IsLongJson;
        ShortestLength = original.ShortestLength;
        IsTypeJson = original.IsTypeJson;
        Digits = IntDigits.Unknown;
        Pieces = null;
    }

    /// <summary>The value with each part that may name a place given again, as <see cref="Places"/> changes it, and every other fact as it is.</summary>
    public Value WithPlaces(
        Shape shape, EquatableArray<IrNullReason> because, UnknownShape? jsonWhy, EquatableArray<TextPiece>? pieces, string? maskedBy, ComputedAgain? computedAgain, ComputedAgain? differs, IrNullReason? copied,
        EquatableArray<IrNullReason> listConverted) =>
        this with { Shape = shape, NullableBecause = because, JsonWhy = jsonWhy, MaskedBy = maskedBy, ComputedAgain = computedAgain, Differs = differs, Copied = copied, ListConverted = listConverted, Digits = Digits, Pieces = pieces };

    /// <summary>
    /// For an <c>int</c>, how many integer digits the server counts for it beside a decimal (<see cref="IntDigits"/>):
    /// <see cref="IntDigits.OfType"/> for a column, a variable, a parameter, a function's result or arithmetic; a literal its
    /// own, carried through a derived table, view column or CTE that does not recurse (one that does is never a constant,
    /// observed: A_recursive_ctes_column_is_not_a_constant_even_when_every_member_is_one_literal); a NULL cast to int 1; a CASE,
    /// IIF, CHOOSE, COALESCE or ISNULL that the server may fold to one of its literals a range, from the fewest of them to 10
    /// (<see cref="IntDigits.Foldable"/>). Unknown (any of 1 to 10) when no rule said. Read only for an <c>int</c>.
    /// </summary>
    public IntDigits Digits { get; init; } = IntDigits.Unknown;

    /// <summary>
    /// For a string, what its text is made of, as far as it may be JSON assembled as text (<see cref="TextPiece"/>): literals,
    /// numbers and escaped strings written as text, JSON values, a <c>string_agg</c> of them. <see cref="JsonAssembly"/> reads
    /// what JSON the pieces make where the text is read as JSON. Null when no rule said, which claims nothing. Dropped by
    /// <c>with</c>, as <see cref="Digits"/> is: an operation that changes the text must not keep its pieces, so only a rule that
    /// states them passes them on.
    /// </summary>
    public EquatableArray<TextPiece>? Pieces { get; init; }

    /// <summary>
    /// For a value read from a masked column, or computed from one, the column, as a message names it (<c>the masked column sales.customer.email</c>), or what can't be read and is
    /// taken to be masked (<c>Typer.TakenAsMasked</c>): a caller without
    /// <c>UNMASK</c> receives the mask in its place, so it claims no more than <see cref="Masked"/> leaves. Null for any other
    /// value. A fact of its own, joined as either side's: a value of either a masked or an unmasked column may be the mask. Kept by
    /// <c>with</c>, so that a rule that forgets it can't drop it; <see cref="Typer.Expression"/> also masks whatever an expression
    /// computes from a masked value, whatever rule computed it.
    /// </summary>
    public string? MaskedBy { get; init; }

    /// <summary>
    /// For a value a relation's column holds that the server may compute again where it is read (a CLR scalar function's call, or
    /// a T-SQL one's that reaches one), the call: a filter, a branch or <c>COALESCE</c> that tests the column then proves nothing
    /// of what is read (<see cref="Inference.ComputedAgain"/>). Set where a select list's column is made, and cleared where rows are
    /// stored. A fact of its own, joined as either side's, and kept by <c>with</c>, as <see cref="MaskedBy"/> is.
    /// </summary>
    public ComputedAgain? ComputedAgain { get; init; }

    /// <summary>
    /// For an inline function's parameter given an argument that may give another value each time it is evaluated, why it is still
    /// nullable where it was tested: the server puts the argument in the parameter's place, once for each place it is read. Only a
    /// parameter holds one, and what reads the parameter drops it (<c>Typer.Branched</c>), since a column holding it is computed once.
    /// </summary>
    public IrNullReason? Copied { get; init; }

    /// <summary>
    /// For a column of a query that reads no table, the call in it that may give another value each time. The server puts such a
    /// column's expression in place of the column of a <c>UNION ALL</c> or a <c>VALUES</c> list of several rows, and computes it
    /// again where that is read, so there it becomes <see cref="ComputedAgain"/>. Alone it says nothing.
    /// </summary>
    public ComputedAgain? Differs { get; init; }

    /// <summary>
    /// For a value a <c>UNION</c>, a <c>UNION ALL</c> or a <c>VALUES</c> list of several rows converts to its column's type, why that conversion may
    /// give NULL, by the caller's options. The server takes such a column of columns that are never null for never null itself, so a declared result
    /// set's <c>NOT NULL</c> lets the NULL through, where it checks any other conversion's (observed:
    /// <c>A_not_null_column_of_the_same_type_lets_through_a_null_a_set_operation_made_by_rounding</c>). Set where a set operation's column is made,
    /// passed on by what reads the column, and cleared where rows are stored. Each is among <see cref="NullableBecause"/> too, until something
    /// proves the value isn't null. Joined as both sides', and kept by <c>with</c>, as <see cref="ComputedAgain"/> is.
    /// </summary>
    public EquatableArray<IrNullReason> ListConverted { get; init; } = [];

    /// <summary>
    /// For a string claimed as long as the widest character of a collation that isn't known makes it
    /// (<c>Typer.ByCharacters</c>), the least length it may have; null for any other. Kept by <c>with</c>: it only holds back a
    /// warning.
    /// </summary>
    public int? ShortestLength { get; init; }

    /// <summary>
    /// Whether it is a graph table's id, or computed from one (<c>Typer.GraphIds.cs</c>): JSON that <c>FOR JSON</c> nests as an
    /// object, while <c>json_object</c> and <c>json_array</c> nest it as the object or as escaped text as the plan decides
    /// (docs/decisions/0186-a-graph-id-is-json-text-holding-its-object.md). An expression over a value with the mark is unknown
    /// unless its rule was observed for an id. A fact of its own, joined as either side's, and kept by <c>with</c>, as
    /// <see cref="MaskedBy"/> is.
    /// </summary>
    public bool IsGraphId { get; init; }

    /// <summary>
    /// For JSON built here, whether its own type is surely one that holds any text, <c>nvarchar(max)</c> or json. <c>FOR JSON</c>, the
    /// constructors and <c>json_modify</c> give one, and <c>json_query</c> only over a string of max: over a shorter one it gives
    /// <c>nvarchar(4000)</c>, which cuts a longer <c>varchar</c> beside it (<see cref="Typer"/>, "JSON text that is cut"). False where no rule said,
    /// which claims less, and for any other value. Kept by <c>with</c>, and joined as both sides'.
    /// </summary>
    public bool IsLongJson { get; init; }

    /// <summary>
    /// For JSON, whether its SQL type is <c>json</c>, and not a string or a vector: JSON of the type <c>json</c> nests as JSON
    /// whatever it goes through, and one value of it makes a CASE, a COALESCE, a UNION ALL or a constructor of it <c>json</c> too
    /// (observed: <c>A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max</c>). Null where no rule said, which claims
    /// neither. Kept by <c>with</c>, and joined flat. Read through <see cref="Typer"/>'s <c>OfTypeJson</c>, since an unknown value that a rule
    /// hands back may carry its operand's.
    /// </summary>
    public bool? IsTypeJson { get; init; }

    /// <summary>Whether it is masked (<see cref="MaskedBy"/>).</summary>
    public bool IsMasked => MaskedBy is not null;

    /// <summary>
    /// This value as a caller without <c>UNMASK</c> receives it, when it is read from the masked column <paramref name="by"/> or
    /// computed from one: of the same type, null exactly when the value is (a mask keeps NULL and never makes one), and with only
    /// the facets a mask keeps (<see cref="ScalarFacets.Masked"/>). A string holding JSON becomes a string of its type, since the
    /// mask is no JSON; so does live JSON, unknown, since the server writes the mask in its place without quotes, which is not JSON
    /// (observed: <c>Json_computed_from_a_masked_column_is_its_mask_and_not_json</c>); unknown JSON stays the unknown it is. Masking
    /// a masked value changes nothing.
    /// </summary>
    /// <param name="by">The masked column, as a message names it.</param>
    /// <param name="at">Where the value is read, for an unknown's location.</param>
    public Value Masked(string by, SourceLocation at)
    {
        if (IsLiveJson)
        {
            return Why is not null
                ? this with { MaskedBy = MaskedBy ?? by, Digits = Digits }
                : new Value(
                    new UnknownShape(IrUnknownReason.JsonShapeUnknown, $"This JSON is computed from {by}, so a caller without UNMASK receives its mask in its place, which is not JSON.", at),
                    NullableBecause,
                    IsLiveJson: true)
                {
                    MaskedBy = by,
                    IsTypeJson = IsTypeJson,
                    Digits = Digits,
                };
        }

        var shape = Shape switch
        {
            ScalarShape scalar => scalar.WithFacets(MaskedFacets(scalar, at)),
            JsonTextShape { Text: { } text } => text.WithFacets(MaskedFacets(text, at)),
            JsonTextShape => SqlTypes.ToConvertedShape(new ScalarType(BuiltInType.NVarChar, -1), at),
            _ => Shape,
        };
        return this with { Shape = shape, JsonWhy = null, MaskedBy = MaskedBy ?? by, Digits = Digits };
    }

    /// <summary>
    /// The same value with other reasons it may be null: a filter proving it non-null, an outer join or a rollup adding a reason.
    /// Whether it may be null says nothing of what it is, so every other fact is passed on.
    /// </summary>
    public Value WithNullableBecause(EquatableArray<IrNullReason> because) => this with { NullableBecause = because, Digits = Digits, Pieces = Pieces };

    /// <summary>
    /// The value of one of the rows an aggregate or a window reads, or of a column UNPIVOT lists, null for these reasons. It
    /// keeps every fact but the digits: it is no constant, even over a literal that is the same in every row, so an
    /// <c>int</c> counts its type's (observed:
    /// What_an_aggregate_or_a_window_picks_counts_its_types_digits_though_every_row_has_one_literal).
    /// </summary>
    public Value PickedFromRows(EquatableArray<IrNullReason> because) => this with { NullableBecause = because, Digits = IntDigits.OfType, Pieces = Pieces };

    /// <summary>A value of a column, a variable or a computed result: one the server never folds, so <see cref="Digits"/> are its type's.</summary>
    public static Value Computed(Shape shape, EquatableArray<IrNullReason> nullableBecause, bool isLiveJson = false) =>
        new(shape, nullableBecause, isLiveJson) { Digits = IntDigits.OfType };

    public static Value Unknown(UnknownShape shape) =>
        new(shape, [new IrNullReason(IrNullRule.Unknown, shape.At.ToString())]);

    // ---- the knowledge join --------------------------------------------------------------------------------------

    /// <summary>
    /// The knowledge join: a value that is either <paramref name="a"/> or <paramref name="b"/>, null if either may be, of a
    /// shape both fit. What a place holds where paths meet after a branch, where a write adds values to a column of a
    /// temporary table, and where a recursive CTE's members add rows to its anchor's. It is not the server's rule for the type
    /// of a <c>CASE</c> or a set operation, which is <see cref="TypeChain.Of"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It joins each fact in its own lattice: the reasons in <see cref="NullReasons"/>, the digits in <see cref="IntDigits"/>,
    /// the pieces flat (the same pieces stay, any others are none known), and the shape, with whether it is live JSON, in
    /// <see cref="JoinShapes"/>. The JSON's why, a witness, is the left
    /// side's when it has one. An unknown shape allows null, which the reasons then say unless both sides have the same one, whose
    /// reasons are then the two's; and it has no why of its own: an
    /// unknown is what <c>json_query</c> over it gives anyway. It is marked as never raw, or as surely JSON, only where both sides are.
    /// </para>
    /// <para>
    /// <b>Laws</b> (held by <c>LatticeLawTests</c>): idempotent as a record, and associative and commutative up to
    /// witnesses (<see cref="Same"/>). Joining values the same up to witnesses gives the left one back as a
    /// record, so an iteration that keeps its state on the left stops when a pass adds nothing.
    /// </para>
    /// </remarks>
    /// <param name="at">Where the two meet, for an unknown.</param>
    /// <param name="what">What holds the two, for an unknown's detail.</param>
    public static Value Join(Value a, Value b, SourceLocation at, string what)
    {
        // Each side is masked before the join, not the join after it: the join keeps the left side's source for a fact both have,
        // and what a mask keeps depends on the source, so masking after it would depend on the order of the sides.
        // A value either side may compute again may be computed again, whichever side gives it.
        // A graph id on either side makes the join one.
        var again = a.ComputedAgain ?? b.ComputedAgain;
        var converted = NullReasons.Join(a.ListConverted, b.ListConverted);
        var id = a.IsGraphId || b.IsGraphId;
        if ((a.MaskedBy ?? b.MaskedBy) is not { } by)
        {
            var plain = JoinUnmasked(a, b, at, what);
            return again is null && converted.Count == 0 && !id ? plain : plain with { ComputedAgain = again, ListConverted = converted, IsGraphId = id, Digits = plain.Digits, Pieces = plain.Pieces };
        }

        var joined = JoinUnmasked(a.Masked(by, at), b.Masked(by, at), at, what);
        return joined with { MaskedBy = by, ComputedAgain = again, ListConverted = converted, IsGraphId = id, Digits = joined.Digits, Pieces = joined.Pieces };
    }

    /// <summary>
    /// <see cref="Join"/> of one or more values, one after another in their order.
    /// </summary>
    /// <remarks>
    /// A set of values grows with each join, so a long list would take the square of its length. For scalars of one type with no mask,
    /// their least lengths in one unit, joining each half first gives the same record. For others it needn't: which side's
    /// unknown is kept, what a mask leaves, and the least length that two in different units both allow
    /// (<see cref="ScalarFacets.Join"/>) may depend on which join comes first. So those are joined one at a time.
    /// </remarks>
    public static Value JoinAll(IReadOnlyList<Value> values, SourceLocation at, string what)
    {
        return values[0].Shape is ScalarShape first
            && values.All(v => v is { MaskedBy: null, IsLiveJson: false, Shape: ScalarShape own } && first.SameType(own))
            && values.Select(v => ((ScalarShape)v.Shape).Type.Facets?.MinLength?.Unit).OfType<IrLengthUnit>().Distinct().Count() < 2
            ? Of(0, values.Count)
            : values.Skip(1).Aggregate(values[0], (a, b) => Join(a, b, at, what));

        Value Of(int start, int count) =>
            count == 1 ? values[start] : Join(Of(start, count / 2), Of(start + (count / 2), count - (count / 2)), at, what);
    }

    /// <summary>The facets a mask of <paramref name="scalar"/> keeps: its type's (<see cref="ScalarFacets.Masked"/>).</summary>
    private static IrFacets? MaskedFacets(ScalarShape scalar, SourceLocation at) =>
        ScalarFacets.Masked(scalar.Type.Facets, scalar.BuiltIn is { } type && SqlTypes.ToConvertedShape(type, at) is ScalarShape own ? own.Type.Facets : null);

    /// <summary>The join of every fact but <see cref="MaskedBy"/>, which <see cref="Join"/> applies to it.</summary>
    private static Value JoinUnmasked(Value a, Value b, SourceLocation at, string what)
    {
        var because = NullReasons.Join(a.NullableBecause, b.NullableBecause);
        var (shape, live, notJson) = JoinShapes(a, b, at, what);
        var same = a.stated == b.stated && a.IsLiveJson == b.IsLiveJson;
        if (shape is UnknownShape unknown)
        {
            return new Value(unknown, same ? because : WithUnknown(because, unknown), live)
            {
                Digits = IntDigits.Join(a.Digits, b.Digits),
                IsLongJson = live && a.IsLongJson && b.IsLongJson,
                IsTypeJson = a.IsTypeJson == b.IsTypeJson ? a.IsTypeJson : null,
            }.MarkedAsEach([a, b]);
        }

        return new Value(shape, because, live, a.JsonWhy ?? b.JsonWhy ?? notJson)
        {
            IsLongJson = live && a.IsLongJson && b.IsLongJson,
            IsTypeJson = a.IsTypeJson == b.IsTypeJson ? a.IsTypeJson : null,
            Digits = IntDigits.Join(a.Digits, b.Digits),
            Pieces = a.Pieces == b.Pieces ? a.Pieces : null,
        };
    }

    /// <summary>
    /// The shape of a value of either side, and whether it is live JSON: one fact, since a shape means one thing as a SQL value
    /// and another as live JSON. The same shape stays; two scalars of one type keep the facets both prove
    /// (<see cref="ScalarFacets"/>); two JSON texts hold either's content (<see cref="JsonShapes"/>); JSON text beside a string
    /// of its own type, <c>nvarchar(max)</c>, is that string, which may not be JSON, so <c>json_query</c> over it reports why.
    /// Anything else, an unknown on either side included, is unknown: a SQL value cannot be a union. The left side's unknown is
    /// kept, a witness.
    /// </summary>
    /// <returns>The shape, whether it is live JSON, and why its JSON is not known when the join is what made it so.</returns>
    private static (Shape Shape, bool IsLiveJson, UnknownShape? NotJson) JoinShapes(Value a, Value b, SourceLocation at, string what)
    {
        if (a.stated == b.stated && a.IsLiveJson == b.IsLiveJson)
            return (CommonDescriptions.Of(a.stated, b.stated), a.IsLiveJson, null);
        if (a.Why is { } known)
            return (known, false, null);
        if (b.Why is { } other)
            return (other, false, null);

        if (!a.IsLiveJson && !b.IsLiveJson)
        {
            switch (a.Shape, b.Shape)
            {
                case (JsonTextShape x, JsonTextShape y) when JsonShapes.SameText(x.Text, y.Text):
                    return (new JsonTextShape(x.Content is null || y.Content is null ? null : JsonShapes.Join(x.Content, y.Content)) { Text = JoinedText(x.Text, y.Text), IsTypeKnown = x.IsTypeKnown && y.IsTypeKnown }, false, null);
                case (JsonTextShape json, ScalarShape text) when IsTextOf(json, text):
                    return (JoinedText(json.Text, text) ?? text.WithFacets(ScalarFacets.TypeOnly(text.Type.Facets)), false, NotJson(at, what));
                case (ScalarShape text, JsonTextShape json) when IsTextOf(json, text):
                    return (JoinedText(text, json.Text) ?? text.WithFacets(ScalarFacets.TypeOnly(text.Type.Facets)), false, NotJson(at, what));
            }
        }

        if (a.IsLiveJson == b.IsLiveJson && a.Shape is ScalarShape s && b.Shape is ScalarShape t && s.SameType(t))
            return (s.Joined(t, ScalarFacets.Join(s.Type.Facets, t.Type.Facets)), a.IsLiveJson, null);

        return (new UnknownShape(IrUnknownReason.UnsupportedExpression, $"{what} holds values of different shapes on different paths, which are not joined yet.", at), false, null);
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a string of the type <paramref name="json"/>'s text is: its column's type, or
    /// <c>nvarchar(max)</c> for JSON built here.
    /// </summary>
    private static bool IsTextOf(JsonTextShape json, ScalarShape text) => json.Text is { } own ? own.SameType(text) : SqlTypes.IsNVarCharMax(text);

    /// <summary>Two strings of one type joined, with the facets both prove; null when either is not known as one.</summary>
    private static ScalarShape? JoinedText(ScalarShape? a, ScalarShape? b) =>
        a is not null && b is not null ? a.Joined(b, ScalarFacets.Join(a.Type.Facets, b.Type.Facets)) : null;

    private static UnknownShape NotJson(SourceLocation at, string what) =>
        new(IrUnknownReason.JsonShapeUnknown, $"{what} holds JSON built here on some paths and other text on others, which meet {at}.", at);

    /// <summary>
    /// A value of <paramref name="typed"/>'s SQL type that is either <paramref name="typed"/> or <paramref name="other"/>
    /// converted to that type: what a column holds after a write converts a value to the column's type, and what a
    /// recursive CTE's column holds, whose type is its anchor's exactly (SQL Server refuses any other, error 240, observed).
    /// The conversion, then the knowledge join: a scalar of another type converts to one with only the facets its type
    /// proves, and any other shape is joined as it is. The server never folds a column of a table or of a recursive CTE to a
    /// constant (observed: A_recursive_ctes_column_is_not_a_constant_even_when_every_member_is_one_literal), so its digits are
    /// the type's.
    /// </summary>
    /// <param name="recorded">
    /// The document's record of converted unknowns, which gets each unknown <paramref name="other"/> holds when it is converted:
    /// the column keeps its type, so the unknown reaches a result only as a reason it may be null, and the IR lists it where it
    /// reaches (decision 0223).
    /// </param>
    public static Value JoinConverted(Value typed, Value other, SourceLocation at, string what, AssignedUnknowns recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        var converted = other;
        if (typed.Shape is ScalarShape scalar && !typed.IsLiveJson && !(other.Shape is ScalarShape o && !other.IsLiveJson && scalar.SameType(o)))
        {
            recorded.Record(other.Shape);
            converted = new Value(scalar.WithFacets(ScalarFacets.TypeOnly(scalar.Type.Facets)), other.NullableBecause);
        }

        return Join(typed, converted, at, what) with { Digits = IntDigits.OfType };
    }

    /// <summary>
    /// What a declared column of a body's own table reads as, given its declaration and what its writes stored in it (the
    /// join of each value converted to its type, <see cref="Typer.AsStored"/>): both hold, so their facets are met
    /// (<see cref="ScalarFacets.Meet"/>), and it is null only where both allow it, since a NOT NULL column refuses a null. Before
    /// any write (<paramref name="stored"/> null) it holds no row, and reads as its declaration; so does a stored value that is
    /// not a scalar of the declared type. Decision 0155. A <c>vector(n)</c> column that was given a vector not known to hold n is that
    /// unknown (<see cref="Typer.Unchecked(Shape, Value)"/>): its declaration says nothing of it.
    /// </summary>
    public static Value Held(Value declared, Value? stored)
    {
        if (stored?.Shape is NeverShape)
            return declared.WithNullableBecause(declared.NullableBecause.Count == 0 ? [] : stored.NullableBecause);
        if (stored is not null && Typer.Unchecked(declared.Shape, stored) is not null)
            return stored;
        if (stored is null || declared.IsLiveJson || stored.IsLiveJson || declared.Shape is not ScalarShape own || stored.Shape is not ScalarShape held || !own.SameType(held))
            return declared;
        var shape = held.WithFacets(ScalarFacets.Meet(held.Type.Facets, own.Type.Facets));
        return Computed(shape, declared.NullableBecause.Count == 0 ? [] : stored.NullableBecause) with { MaskedBy = stored.MaskedBy ?? declared.MaskedBy, Digits = IntDigits.OfType };
    }

    /// <summary>
    /// What a declared column stores from either of two writes or paths (<see cref="Held"/>): the knowledge join, but where nothing
    /// is stored yet (<paramref name="a"/> null) or only NULL is (<see cref="StoredNull"/>), the other side, null for the reasons both give. A NULL says
    /// nothing of a non-null value, so it keeps the facts the other side's values have: a column that holds <c>'G'</c> or NULL is
    /// <c>'G'</c> when it is not null.
    /// </summary>
    public static Value JoinStored(Value? a, Value b, SourceLocation at, string what)
    {
        if (a is null)
            return b;
        if (a.Shape is NeverShape || b.Shape is NeverShape)
        {
            var (some, other) = a.Shape is NeverShape ? (b, a) : (a, b);
            return some.WithNullableBecause(NullReasons.Join(some.NullableBecause, other.NullableBecause));
        }

        return Join(PaddedBeside(a, b), PaddedBeside(b, a), at, what);
    }

    /// <summary>
    /// <paramref name="value"/> for <see cref="JoinStored"/> beside <paramref name="other"/>: an exact string set beside a padded
    /// one is read as padded, each item without its trailing spaces, so that the join keeps a set where unlike matches would
    /// drop it. Every item of the exact set is one of those followed by spaces. A temporary table holds an item with and without
    /// its trailing spaces in an exact set (decision 0229), and a filter's set beside it is padded.
    /// </summary>
    private static Value PaddedBeside(Value value, Value other) =>
        value.Shape is ScalarShape { Type.Facets: { Values: { Match: IrExactMatch } set } facets } scalar
        && other.Shape is ScalarShape { Type.Facets.Values.Match: IrPaddedMatch }
        && set.Items.Count > 0 && set.Items.All(i => i.IsString)
            ? value with
            {
                Shape = scalar.WithFacets(facets with
                {
                    Values = set with
                    {
                        Items = [.. set.Items.Select(i => i.Text.TrimEnd(' ')).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(t => new IrValue(t, IsString: true))],
                        Match = IrValueMatch.Padded,
                    },
                }),
                Digits = value.Digits,
                Pieces = value.Pieces,
            }
            : value;

    /// <summary>
    /// A write of NULL alone, for <see cref="JoinStored"/>: no value but NULL, for <paramref name="because"/>. Its shape is
    /// <see cref="NeverShape"/>, no value at all, which never leaves the stored facts: <see cref="Held"/> reads it as the
    /// declaration, null for these reasons.
    /// </summary>
    public static Value StoredNull(EquatableArray<IrNullReason> because, SourceLocation at) => new(new NeverShape(at), because);

    /// <summary>
    /// Whether two values say the same: equal but for witnesses, which a join keeps from its left side. The reasons are
    /// compared as sets (<see cref="NullReasons.Same"/>), a scalar's facets ignoring their sources and value sets' order
    /// (<see cref="ScalarFacets.Same"/>), JSON content up to its unions' order (<see cref="JsonShapes.Same"/>), and an unknown,
    /// or the JSON's why, as any other. Everything else, the digits, the pieces and whether it is live JSON among them, is
    /// compared exactly. The convergence test of a fixed point is structural equality, which is finer: it can cost a pass, never stop
    /// one early.
    /// </summary>
    public static bool Same(Value a, Value b) =>
        NullReasons.Same(Explained(a), Explained(b))
        && a.Digits == b.Digits
        && a.IsLiveJson == b.IsLiveJson
        && a.IsMasked == b.IsMasked
        && (a.ComputedAgain is null) == (b.ComputedAgain is null)
        && (a.Copied is null) == (b.Copied is null)
        && (a.Differs is null) == (b.Differs is null)
        && NullReasons.Same(a.ListConverted, b.ListConverted)
        && a.IsGraphId == b.IsGraphId
        && a.IsLongJson == b.IsLongJson
        && a.IsTypeJson == b.IsTypeJson
        && (a.JsonWhy is null) == (b.JsonWhy is null)
        && a.Pieces == b.Pieces
        && a.IsNeverRaw == b.IsNeverRaw
        && a.IsSurelyJson == b.IsSurelyJson
        && JsonShapes.Same(a.stated, b.stated);

    /// <summary>
    /// Whether every value <paramref name="a"/> allows, <paramref name="b"/> allows: the product of the facts' orders. Anything
    /// is below a value of unknown shape (but for its reasons, which still say why it may be null, and its marks, which it must have too); otherwise the same
    /// liveness, the reasons a subset (<see cref="NullReasons.Below"/>), the digits within the other's (<see cref="IntDigits.Below"/>),
    /// the same pieces or the other's none known,
    /// and the shape below the other's: JSON text below a string of <c>nvarchar(max)</c> that proves only what its type does,
    /// and anything else by <see cref="JsonShapes.Below"/>. Written apart from <see cref="Join"/>, so that the law tests can
    /// check the join against it.
    /// </summary>
    public static bool Below(Value a, Value b)
    {
        if (!NullReasons.Below(Explained(a), Explained(b)) || !IntDigits.Below(a.Digits, b.Digits) || (b.Pieces is not null && a.Pieces != b.Pieces)
            || (b.IsTypeJson is not null && a.IsTypeJson != b.IsTypeJson) || (a.IsMasked && !b.IsMasked) || (a.ComputedAgain is not null && b.ComputedAgain is null)
            || !NullReasons.Below(a.ListConverted, b.ListConverted))
        {
            return false;
        }

        if (b.Why is not null)
            return (a.IsNeverRaw || !b.IsNeverRaw) && (a.IsSurelyJson || !b.IsSurelyJson);
        if (a.IsLiveJson != b.IsLiveJson || (b.IsLongJson && !a.IsLongJson))
            return false;
        return (a.Shape, b.Shape) switch
        {
            (JsonTextShape, ScalarShape { Type: var text } shape) when SqlTypes.IsNVarCharMax(shape) => !a.IsLiveJson && ScalarFacets.Same(text.Facets, ScalarFacets.TypeOnly(text.Facets)),
            _ => JsonShapes.Below(a.stated, b.stated),
        };
    }

    /// <summary>
    /// The reasons a value may be null that say something of it: of a value of unknown shape, those that do not merely name
    /// the unknown, which is a witness (any unknown allows null).
    /// </summary>
    private static IEnumerable<IrNullReason> Explained(Value value) =>
        value.Why is not null ? value.NullableBecause.Where(r => r.Rule != IrNullRule.Unknown) : value.NullableBecause;

    /// <summary>A value whose shape is unknown proves nothing, so it may be null, which its reasons say.</summary>
    private static EquatableArray<IrNullReason> WithUnknown(EquatableArray<IrNullReason> because, UnknownShape unknown) =>
        NullReasons.Join(because, [new IrNullReason(IrNullRule.Unknown, unknown.At.ToString())]);

}
