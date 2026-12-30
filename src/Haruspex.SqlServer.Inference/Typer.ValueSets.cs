using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

// A value set converted to a type, and the sets of an expression that returns one of its operands' values: CASE, IIF, CHOOSE,
// COALESCE, ISNULL, a set operation's column, a VALUES column and a value stored (decision 0229). README.md in this folder
// ("Closed value sets through expressions") gives the rules; LiteralValueSetObservationTests in the differential tests checks
// each form against the server.
internal sealed partial class Typer
{
    /// <summary>
    /// The set of values an expression returns when it returns one of <paramref name="values"/>, each converted to its type
    /// <paramref name="type"/>: the union of their sets, each converted (<see cref="ConvertedSet"/>). Null when any has no set or
    /// a set that doesn't hold once converted, when the sets are of different matches (but for an exact one beside a padded one) or kinds, and when no item is left (each
    /// converted item overflowed, which is an error or NULL, not a value). Where every set is an expression's, its source is
    /// <paramref name="at"/> when <paramref name="here"/> (a CASE, a COALESCE: the expression whose values they are), else each
    /// expression's (a set operation's queries). Trailing spaces may be cut as <see cref="PaddingCut"/> says, which <paramref name="beside"/> is for.
    /// </summary>
    private static IrValueSet? JoinedSets(IEnumerable<Value> values, ScalarType type, SourceLocation at, bool here = true, bool beside = false)
    {
        var sets = new List<IrValueSet>();
        foreach (var value in values)
        {
            if (value.Shape is not ScalarShape { BuiltIn: { } from, Type.Facets.Values: { } set }
                || ConvertedSet(set, from, type, PaddingCut(value, type, beside), stored: false) is not { } converted)
            {
                return null;
            }

            sets.Add(converted);
        }

        var merged = Merged(sets);
        return merged is not null && here && merged.From.All(f => f.Kind == IrFactSourceKind.Expression)
            ? merged with { From = [new IrFactSource(IrFactSourceKind.Expression, at.ToString())] }
            : merged;
    }

    /// <summary>
    /// A value that the server may compute again, or an <c>ISNULL</c>'s or an <c>INTERSECT</c>'s over one read twice, where it is a whole number, a <c>float</c>, a <c>real</c>
    /// or money that may be null: with no value set and no range but its type's, since the value may not be one the query gives (decision 0150). Any other value as it is.
    /// </summary>
    /// <remarks>
    /// It goes by the base type, so an alias type is as the type it names.
    /// </remarks>
    private static Value WithNoSet(Value value)
    {
        if (value.NullableBecause.Count == 0
            || value.Shape is not ScalarShape { BuiltIn: { Family: TypeFamily.Integer or TypeFamily.Money or TypeFamily.Approximate } type, Type.Facets: { } facets } scalar)
        {
            return value;
        }

        var own = SqlTypes.OwnFacets(type);
        var kept = facets with { Values = null, Min = OfType(facets.Min, own?.Min), Max = OfType(facets.Max, own?.Max) };
        return kept == facets ? value : value with { Shape = scalar.WithFacets(kept.IsEmpty ? null : kept), Digits = value.Digits, Pieces = value.Pieces };

        static IrBound? OfType(IrBound? bound, IrBound? type) => bound?.From.Kind == IrFactSourceKind.Type ? bound : type;
    }

    /// <summary>
    /// A select list's column, once it is marked: with no value set where the server may compute it again (<see cref="WithNoSet"/>). Every value a client reads is such a column, written
    /// (<see cref="Projected"/>) or given by a star (<see cref="Expand"/>), an <c>OUTPUT</c>'s included, or a set operation's (<see cref="SetColumn"/>). What a <c>VALUES</c> list or an
    /// <c>UNPIVOT</c> gives is read by one, and carries its mark there.
    /// </summary>
    private static Value AsColumn(Value value) =>
        value.ComputedAgain is not null || value.NullableBecause.Any(r => r.Rule == IrNullRule.ComputedAgain) ? WithNoSet(value) : value;

    /// <summary>Whether a value may be null because it is read twice.</summary>
    private static bool IsReadTwice(Value value) => value.NullableBecause.Any(r => r.Rule == IrNullRule.ReadTwice);

    /// <summary>
    /// The value of an expression that returns one of <paramref name="taken"/>, each converted to its type <paramref name="type"/>: with their
    /// joined set (<see cref="JoinedSets"/>), and at most its length, not exactly, where one's padding may be cut (<see cref="PaddingCut"/>).
    /// </summary>
    /// <param name="value">The value, without a set.</param>
    /// <param name="taken">The values it may be.</param>
    /// <param name="operands">Every value written, those no row takes among them.</param>
    /// <param name="type">Its type.</param>
    /// <param name="at">Where it is.</param>
    private static Value WithJoined(Value value, IReadOnlyList<Value> taken, IReadOnlyList<Value> operands, ScalarType type, SourceLocation at)
    {
        var beside = HasTwoChars(operands);
        return WithSet(OfLength(value, taken, type, at, beside), JoinedSets(taken, type, at, beside: beside));
    }

    /// <summary>
    /// The value of an expression that returns one of <paramref name="taken"/> in its type <paramref name="type"/>: padded to its length where that is a fixed one and
    /// each it may return is, or is of another type or length, which the server pads as it converts it; at most its length otherwise.
    /// Why: docs/decisions/0285-an-exact-length-is-a-fact-of-the-value.md.
    /// </summary>
    /// <param name="value">The value, of its type alone.</param>
    /// <param name="taken">The values it may be.</param>
    /// <param name="type">Its type.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="beside">Whether two of its operands are a <c>char(n)</c> (<see cref="PaddingCut"/>).</param>
    private static Value OfLength(Value value, IReadOnlyList<Value> taken, ScalarType type, SourceLocation at, bool beside) =>
        type.IsFixedLength && taken.All(v => !PaddingCut(v, type, beside) && !(TypeOf(v) == type && MayBeShort(v))) ? Padded(value, type, at) : value;

    /// <summary>A value of the type alone, with the length the type pads a value to: for one that is converted from another type or length, or made of the type.</summary>
    private static Value Padded(Value value, ScalarType type, SourceLocation at) =>
        value with { Shape = SqlTypes.ToConvertedShape(type, at), Digits = value.Digits, Pieces = value.Pieces };

    /// <summary>
    /// Whether a value of a fixed-length type may be shorter than the type: not known to be padded. An <c>nchar(n)</c> is where it is known to hold all but the last code
    /// unit, which a conversion leaves out of a surrogate pair that doesn't fit; an <c>nchar(1)</c> converted always may be.
    /// </summary>
    private static bool MayBeShort(Value value) =>
        value.Shape switch { ScalarShape scalar => scalar, JsonTextShape { Text: { } text } => text, _ => null } is { BuiltIn: { IsFixedLength: true } type } shape
        && !(shape.Type.Facets?.Length is { IsFixed: true }
            || (type.IsNational && shape.Type.Facets?.MinLength is { From.Kind: IrFactSourceKind.Type } least && least.FewestUtf16Units >= type.Length - 1));

    /// <summary>Whether two or more of an expression's operands are a <c>char(n)</c>, of any length: one of them may then be cut (<see cref="PaddingCut"/>).</summary>
    private static bool HasTwoChars(IEnumerable<Value> operands) => operands.Count(v => TypeOf(v) is { } type && IsChar(type)) > 1;

    private static bool IsChar(ScalarType type) => type is { IsString: true, IsNational: false, IsVarying: false };

    /// <summary>
    /// Whether <paramref name="value"/> may lose its trailing spaces in an expression of type <paramref name="to"/>, which the server cuts under the caller's
    /// <c>ANSI_PADDING</c> off, and haruspex doesn't see that setting (observed: A_conversion_to_varchar_cuts_trailing_spaces_under_the_callers_ansi_padding_off,
    /// A_char_beside_a_computed_char_loses_its_trailing_spaces_under_the_callers_ansi_padding_off). Into a <c>varchar(n)</c>, a string of any other type does
    /// (<see cref="ConversionCuts"/>). Into a <c>char(n)</c>, which otherwise pads, a <c>char</c> beside another does, though both are of one length and even where no
    /// row takes the other. Which one depends on their order and on whether each is a column or computed, which a value doesn't tell, so either may be. One cut already stays cut.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="to">The expression's type.</param>
    /// <param name="beside">Whether the expression is a CASE, a COALESCE, an ISNULL, a GREATEST or a LEAST of two or more <c>char</c> values (<see cref="HasTwoChars"/>).</param>
    private static bool PaddingCut(Value value, ScalarType to, bool beside) =>
        TypeOf(value) is { } from
        && (ConversionCuts(from, to) || (IsChar(from) && IsChar(to) && (beside || (from == to && value.Shape is ScalarShape { Type.Facets.Length.IsFixed: false }))));

    /// <summary>
    /// Whether converting a string without a <c>max</c> length to <paramref name="to"/> may cut its trailing spaces: into another <c>varchar(n)</c>, wherever the
    /// value is converted. A national string keeps its spaces, and so does a <c>max</c> one (observed as <see cref="PaddingCut"/> says).
    /// </summary>
    private static bool ConversionCuts(ScalarType from, ScalarType to) =>
        from.IsString && to is { IsString: true, IsNational: false, IsMax: false, IsVarying: true } && from != to;

    /// <summary>A <c>char(n)</c> or <c>binary(n)</c> value whose padding may be cut: at most its length, its digits and pieces kept.</summary>
    internal static Value Unfixed(Value value) =>
        value.Shape is ScalarShape { BuiltIn.IsPaddingCutWithoutAnsiPadding: true, Type.Facets: { Length: { IsFixed: true } length } facets } padded
            ? value with { Shape = padded.WithFacets(facets with { Length = length with { IsFixed = false } }), Digits = value.Digits, Pieces = value.Pieces }
            : value;

    /// <summary>The value with <paramref name="set"/> as its value set, its digits and pieces kept; unchanged when there is no set.</summary>
    private static Value WithSet(Value value, IrValueSet? set) =>
        set is not null && value.Shape is ScalarShape scalar
            ? value with { Shape = scalar.WithFacets((scalar.Type.Facets ?? new IrFacets()) with { Values = set }), Digits = value.Digits, Pieces = value.Pieces }
            : value;

    /// <summary>
    /// The union of sets of one match and one kind, strings in ordinal order and numbers in numeric order, each once (a number
    /// compared by its value, so <c>1</c> and <c>1.0</c> are one); null when they differ in match or kind, or hold no item. An
    /// empty set adds nothing: it is a value that converted to no value of the type. An exact set beside a padded one is read as padded
    /// (<see cref="IrValueSet.AsPadded"/>): a <c>char(n)</c> column's under a binary collation beside a <c>varchar</c>'s.
    /// </summary>
    private static IrValueSet? Merged(List<IrValueSet> sets)
    {
        sets = [.. sets.Where(s => s.Items.Count > 0)];
        if (sets.Any(s => s.Match is IrPaddedMatch))
            sets = [.. sets.Select(s => s.AsPadded())];
        if (sets.Count == 0 || sets.Select(s => s.Match).Distinct().Count() > 1 || sets.Select(s => s.Items.Any(i => i.IsString)).Distinct().Count() > 1)
            return null;

        var items = sets.SelectMany(s => s.Items).ToList();
        IReadOnlyList<IrValue> merged;
        if (items.Any(i => i.IsString))
        {
            merged = [.. items.DistinctBy(i => i.Text, StringComparer.Ordinal).OrderBy(i => i.Text, StringComparer.Ordinal)];
        }
        else
        {
            // The first of those equal as numbers is kept.
            var numbers = new SortedDictionary<ExactDecimal, IrValue>(Comparer<ExactDecimal>.Create((a, b) => a.CompareTo(b)));
            foreach (var item in items)
            {
                if (!ExactDecimal.TryParse(item.Text, out var number))
                    return null;
                numbers.TryAdd(number, item);
            }

            merged = [.. numbers.Values];
        }

        return new IrValueSet([.. merged], sets[0].Match, [.. sets.SelectMany(s => s.From).Distinct()]);
    }

    /// <summary>
    /// The rows an INSERT's VALUES writes, each set of strings cut as the server cuts it when it combines the rows, before any is
    /// stored: where a column has a national string in one row and none of max, a varchar of over 4000 characters in another is
    /// cut to 4000, whatever the column written is (observed: <c>long_insert_cut</c> and the forms after it in
    /// LiteralValueSetObservationTests). One row alone is combined with nothing.
    /// </summary>
    /// <param name="rows">The rows' values, as many in each.</param>
    internal static List<IReadOnlyList<Value>> CutBesideNational(List<IReadOnlyList<Value>> rows) =>
        [.. rows.Select((r, n) => (IReadOnlyList<Value>)[.. r.Select((value, i) => CutsBesideNational(rows, n, i) ? CutToNational(value) : value)])];

    /// <summary>Whether a value of an INSERT's VALUES may be cut to 4000 characters before it is stored (<see cref="CutBesideNational"/>).</summary>
    /// <remarks>JSON built here is national, and of max where <see cref="Value.IsLongJson"/> says so; any other may be of 4000 characters at most.</remarks>
    /// <param name="rows">The rows' values.</param>
    /// <param name="row">Which row the value is in.</param>
    /// <param name="column">Which column it is in.</param>
    internal static bool CutsBesideNational(List<IReadOnlyList<Value>> rows, int row, int column) =>
        StringOf(rows[row][column]) is { IsNational: false } own && own.Length > BuiltInType.NVarChar.MostLength
        && rows.Any(r => r[column].IsLiveJson || StringOf(r[column]) is { IsNational: true })
        && !rows.Any(r => r[column].IsLongJson || StringOf(r[column]) is { IsMax: true });

    /// <summary>
    /// A value whose set holds a string of over 4000 characters, with each such string cut to 4000; JSON text as a string that may not
    /// be JSON; any other unchanged.
    /// </summary>
    private static Value CutToNational(Value value)
    {
        // JSON cut short isn't JSON: what is left is a string of the value's type.
        if (value.Shape is JsonTextShape { Text: { } text })
            return value with { Shape = text.WithFacets(ScalarFacets.TypeOnly(text.Type.Facets)) };
        var national = ScalarType.CharacterString(national: true, varying: true, BuiltInType.NVarChar.MostLength);
        return value.Shape is ScalarShape { BuiltIn: { } from, Type.Facets.Values: { } set } && HoldsAsLongAs(value, national.Length + 1)
            ? SetReplaced(value, ConvertedSet(set, from, national, cutsPadding: false, stored: false))
            : value;
    }

    /// <summary>Whether a value's set holds a string of at least <paramref name="length"/> characters.</summary>
    private static bool HoldsAsLongAs(Value value, int length) =>
        value.Shape is ScalarShape { Type.Facets.Values: { } set } && set.Items.Any(i => i.IsString && i.Text.Length >= length);

    /// <summary>The value with <paramref name="set"/> in place of its value set, or with none when it is null; its digits and pieces kept.</summary>
    private static Value SetReplaced(Value value, IrValueSet? set) =>
        value.Shape is ScalarShape scalar
            ? value with { Shape = scalar.WithFacets(WithValues(scalar.Type.Facets, set)), Digits = value.Digits, Pieces = value.Pieces }
            : value;

    /// <summary>
    /// A set of strings converted or stored where trailing spaces may be cut (into another <c>varchar</c>, <see cref="ConversionCuts"/>; in a temporary table's
    /// <c>varchar</c>, or its nullable <c>char</c>, made under the caller's ANSI_PADDING off): an exact set holds each item as it is and as it is cut (<see cref="Cut"/>), since
    /// ANSI_PADDING off only takes spaces away and never adds any, so a set none of whose items ends in a space is unchanged
    /// (decision 0229). A padded set already allows any trailing spaces: its items without them.
    /// </summary>
    internal static IrValueSet WithAndWithoutTrailingSpaces(IrValueSet set) => set with
    {
        Items = [.. set.Items
            .SelectMany(i => set.Match is IrPaddedMatch ? [i.Text.TrimEnd(' ')] : new[] { i.Text, Cut(i.Text) })
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(t => new IrValue(t, IsString: true))],
    };

    /// <summary>
    /// A string stored with its trailing spaces cut: one of spaces alone keeps one of them, and an empty one stays empty (observed:
    /// A_temporary_table_keeps_one_space_of_a_value_of_spaces_alone_under_the_callers_ansi_padding_off).
    /// </summary>
    private static string Cut(string text) => text.TrimEnd(' ') is { Length: > 0 } cut ? cut : text.Length == 0 ? "" : " ";

    /// <summary>
    /// A value set converted to <paramref name="to"/>, each item as the server converts it; null when no set is known to hold
    /// there, and empty when every item is a number outside the type, which the conversion makes an error or NULL.
    /// <list type="bullet">
    /// <item><b>Strings</b>, exact or padded, into a string type: each item cut short to the type's length (observed: ISNULL's
    /// second argument, Isnull_converts_its_second_argument_to_the_firsts_type_cutting_a_string_short; a stored one) and padded with
    /// spaces to a fixed length. Where trailing spaces may be lost (<paramref name="cutsPadding"/>), each item as it is and without
    /// them, or with one where it is spaces alone (<see cref="WithAndWithoutTrailingSpaces"/>); a padded set stays padded, its items without them. Into <c>char</c> or <c>varchar</c> only items whose characters the type's
    /// code page has unchanged: in an expression ASCII, which every code page has (<c>N'é'</c> becomes <c>e</c> under a Greek
    /// collation and is lost in a UTF-8 <c>varchar(1)</c>); stored, printable ASCII (<see cref="Storable"/>). A canonical set, or
    /// one under a collation, holds only into a varying type as long, which changes no value: stored, only an
    /// <c>nvarchar</c>.</item>
    /// <item><b>Exact numbers</b> into an exact number type: each item truncated toward zero into an integer and rounded half away
    /// from zero into a decimal's places (observed: A_number_stored_in_fewer_places_is_rounded_and_in_an_integer_truncated, and
    /// for ISNULL), and left out where it is outside the type. Not into <c>bit</c>, which holds 1 for any number but 0, nor
    /// <c>money</c>.</item>
    /// <item>Nothing else: a number into a string (<c>10</c> into <c>varchar(1)</c> is <c>*</c>, into <c>nvarchar(1)</c> an
    /// error), a string into a number or a date.</item>
    /// </list>
    /// </summary>
    /// <param name="stored">Whether the value is stored in a temporary table or table variable, whose code page is tempdb's.</param>
    private static IrValueSet? ConvertedSet(IrValueSet set, ScalarType from, ScalarType to, bool cutsPadding, bool stored)
    {
        if (set.Items.Count == 0)
            return null;
        if (set.Items.All(i => i.IsString))
        {
            if (!from.IsString || !to.IsString)
                return null;
            Func<string, bool> unchanged = stored ? t => Storable(t, to) : t => to.IsNational ? to.IsMax || !t.Any(char.IsSurrogate) : t.All(char.IsAscii);
            if (set.Match is IrCanonicalMatch or IrCollationMatch)
            {
                var asLong = to.IsVarying && (to.IsMax || (!from.IsMax && from.Length <= to.Length));
                return asLong && (to.IsNational || (!stored && set.Items.All(i => unchanged(i.Text)))) ? set : null;
            }

            if (set.Items.Any(i => !unchanged(i.Text)))
                return null;

            var padded = set.Match == IrValueMatch.Padded;
            var items = set.Items
                .Select(i => to.IsMax || i.Text.Length <= to.Length ? i.Text : i.Text[..to.Length])
                .Select(t => padded ? t.TrimEnd(' ') : to.IsVarying || to.IsMax ? t : t.PadRight(to.Length, ' '))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(t => new IrValue(t, IsString: true));
            var converted = set with { Items = [.. items] };
            return cutsPadding ? WithAndWithoutTrailingSpaces(converted) : converted;
        }

        if (set.Items.Any(i => i.IsString) || set.Match != IrValueMatch.Exact || !(from.IsInteger || from.IsDecimal) || !(to.IsInteger || to.IsDecimal))
            return null;
        var numbers = new List<ExactDecimal>();
        foreach (var item in set.Items)
        {
            if (!ExactDecimal.TryParse(item.Text, out var number))
                return null;
            var converted = StoredNumber(number, to.IsInteger ? 0 : to.Scale, toward: to.IsInteger);
            if (WithinType(converted, to) is not { } within)
                return null;
            if (within && !numbers.Any(n => n.CompareTo(converted) == 0))
                numbers.Add(converted);
        }

        return set with { Items = [.. numbers.Order().Select(n => new IrValue(n.ToString(), IsString: false))] };
    }
}
