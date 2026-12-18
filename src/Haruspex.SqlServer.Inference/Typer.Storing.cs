using System.Numerics;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What a write stores in a declared column of a body's own table: the value converted to the column's type. README.md in this
// folder ("A temporary table's columns", "What a declared column stores") gives the rules; the observations they rest on are
// StoredFactsObservationTests in the differential tests (docs/decisions/0155-a-declared-table-holds-what-its-writes-stored.md).
internal sealed partial class Typer
{
    /// <summary>
    /// What a write stores in a declared column: the value converted to the column's type, as the server converts it on the way
    /// in (observed: Each_insert_stores_the_value_converted_to_the_declared_type). Null as the value is, and NULL as well where the
    /// conversion may overflow and the callers' session makes that NULL rather than an error. Its facets are the type's, but for
    /// what a conversion keeps: a value set of strings or exact numbers, each item converted (<see cref="StoredSet"/>), and the
    /// facets of a number that converts unchanged. A literal written is its own one-item set. A value of no SQL type the walk knows
    /// (a declared result's) keeps whether it may be null; one of a shape a conversion isn't modelled for (unknown, live JSON) is
    /// any value of the column's type: its declaration. An unknown value is null for its own reasons too, the unknown among them, as an
    /// assignment's is, and recorded as an assignment records one: a nullable column written it reads nullable because of it, and
    /// the IR lists it (decision 0223).
    /// </summary>
    /// <param name="value">The value written.</param>
    /// <param name="expression">The expression it is read from, when the write has one, so that a literal is read as its value.</param>
    /// <param name="declared">The column's declared value (<c>DeclaredValue</c>).</param>
    /// <param name="cutsPadding">
    /// Whether the column may lose a value's trailing spaces: a temporary table's <c>varchar</c>, or its nullable <c>char</c>,
    /// created while the caller's session has <c>ANSI_PADDING</c> off, which haruspex doesn't see (observed:
    /// A_temporary_tables_varchar_and_nullable_char_lose_trailing_spaces_under_the_callers_ansi_padding_off).
    /// </param>
    /// <param name="received">
    /// Whether <c>INSERT … EXEC</c> writes it, whose overflow fails even under <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off
    /// (observed: Insert_exec_fails_on_an_overflow_whatever_the_callers_options), so it never makes NULL there.
    /// </param>
    /// <param name="at">Where the write is.</param>
    internal Value AsStored(Value value, ScalarExpression? expression, Value declared, bool cutsPadding, bool received, SourceLocation at)
    {
        if (declared.IsLiveJson || declared.Shape is not ScalarShape { BuiltIn: { } to } column)
            return declared;
        var typeOnly = ScalarFacets.TypeOnly(column.Type.Facets);
        if (value.Shape is UnknownShape unknown)
        {
            summaries.Assigned.Record(unknown);
            return declared.WithNullableBecause(NullReasons.Join(declared.NullableBecause, NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.Unknown, unknown.At.ToString())])));
        }

        if (expression is not null && Strip(expression) is NullLiteral)
            return Value.StoredNull(value.NullableBecause, at);
        if (value.IsLiveJson || value.Shape is not (ScalarShape or JsonTextShape)
            || (TypeOf(value) is { } refused && ConversionChart.Of(refused.Type, to.Type) == ConversionKind.Refused))
        {
            return declared;
        }

        // A value of no SQL type the walk knows (a declared result's) is of the column's type once stored, and null where it is, or
        // where its conversion may overflow and the callers' session makes that NULL.
        if (TypeOf(value) is not { } from)
            return Value.Computed(column.WithFacets(typeOnly), NullReasons.Join(value.NullableBecause, received ? [] : Overflow(summaries.Session, at)));

        var operand = (expression is null ? null : OperandOf(value, expression)) ?? Operand.OfType(from);
        var literal = expression is null ? null : LiteralOf(expression);
        var fits = (literal is ({ } written, var negative) ? Conversions.Fits(written, to, negative) : null)
            ?? (Conversions.Converts(operand, to) || Conversions.FailsRatherThanNull(operand, to));
        var because = NullReasons.Join(value.NullableBecause, received
            ? Rounds(value, expression, to) ? PrecisionLoss(summaries.Session, at) : []
            : ConversionReasons(summaries.Session, value, expression, to, fits, at));

        var own = value.Shape switch
        {
            ScalarShape scalar => scalar.Type.Facets,
            JsonTextShape { Text: { } text } => text.Type.Facets,
            _ => null,
        };
        var set = own?.Values ?? (expression is null ? null : LiteralSet([expression], from, expression));
        var stored = set is null ? null : StoredSet(set, from, to, typeOnly, cutsPadding);

        // Every value of the set is outside the type: the write fails, or stores NULL, so it stores no value but NULL.
        if (stored is { Items.Count: 0 })
            return Value.StoredNull(because, at);
        var kept = !to.IsString && own is not null && Conversions.Preserves(operand, to) ? own with { Values = null } : typeOnly;
        var facets = (kept ?? new IrFacets()) with { Values = stored };
        return Value.Computed(column.WithFacets(facets.IsEmpty ? null : facets), because) with { MaskedBy = value.MaskedBy, Digits = IntDigits.OfType };
    }

    /// <summary>
    /// A value set converted to the column's type, as each item is stored; null when no set is known to hold there, and empty when
    /// every item is a number outside the type.
    /// <list type="bullet">
    /// <item><b>Strings</b>, exact or padded, into a string type: each item cut short to the type's length (with <c>ANSI_WARNINGS</c>
    /// on a longer one fails, 2628, and off it is cut, so the cut item holds either way), and padded with spaces to a fixed
    /// length. Where trailing spaces may be lost (<paramref name="cutsPadding"/>), or the set was padded, the items are without
    /// them and the set is padded. Into <c>char</c> or <c>varchar</c> only items of printable ASCII, which every code page has:
    /// another character may be stored as another (<c>N'é'</c> as <c>e</c> under a Greek collation, observed:
    /// A_character_its_code_page_lacks_is_stored_as_another), and a temporary table's code page is tempdb's, which the project
    /// doesn't give. A canonical set, or one under the collation, holds only into an <c>nvarchar</c> as long, which changes no
    /// value.</item>
    /// <item><b>Exact numbers</b> into an exact number type: each item truncated toward zero into an integer and rounded half away
    /// from zero into a decimal's places (observed: A_number_stored_in_fewer_places_is_rounded_and_in_an_integer_truncated), and
    /// left out where it is outside the type, since such a write fails or stores NULL.</item>
    /// </list>
    /// </summary>
    /// <param name="typeOnly">The column's type's facets, whose bounds an item stored must be within.</param>
    private static IrValueSet? StoredSet(IrValueSet set, ScalarType from, ScalarType to, IrFacets? typeOnly, bool cutsPadding)
    {
        if (set.Items.Count == 0)
            return null;
        if (set.Items.All(i => i.IsString))
        {
            if (!from.IsString || !to.IsString)
                return null;
            if (set.Match is IrCanonicalMatch or IrCollationMatch)
                return to.IsNational && to.IsVarying && (to.IsMax || (!from.IsMax && from.Length <= to.Length)) ? set : null;
            if (set.Items.Any(i => !Storable(i.Text, to)))
                return null;

            var padded = set.Match == IrValueMatch.Padded || cutsPadding;
            var items = set.Items
                .Select(i => to.IsMax || i.Text.Length <= to.Length ? i.Text : i.Text[..to.Length])
                .Select(t => padded ? t.TrimEnd(' ') : to.IsVarying || to.IsMax ? t : t.PadRight(to.Length, ' '))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(t => new IrValue(t, IsString: true));
            return set with { Items = [.. items], Match = padded ? IrValueMatch.Padded : IrValueMatch.Exact };
        }

        if (set.Items.Any(i => i.IsString) || set.Match != IrValueMatch.Exact || !(from.IsInteger || from.IsDecimal) || !(to.IsInteger || to.IsDecimal))
            return null;
        var numbers = new List<ExactDecimal>();
        foreach (var item in set.Items)
        {
            if (!ExactDecimal.TryParse(item.Text, out var number))
                return null;
            var stored = StoredNumber(number, to.IsInteger ? 0 : to.Scale, toward: to.IsInteger);
            if (WithinType(stored, typeOnly) && !numbers.Any(n => n.CompareTo(stored) == 0))
                numbers.Add(stored);
        }

        return set with { Items = [.. numbers.Order().Select(n => new IrValue(n.ToString(), IsString: false))] };
    }

    /// <summary>
    /// Whether a string is stored in <paramref name="to"/> as it is written, but for its length: into a national type, unless it holds
    /// a surrogate pair a cut could split; into <c>char</c> or <c>varchar</c>, only printable ASCII.
    /// </summary>
    private static bool Storable(string text, ScalarType to) => to.IsNational
        ? to.IsMax || !text.Any(char.IsSurrogate)
        : text.All(c => c is >= ' ' and <= '~');

    /// <summary>
    /// A number with at most <paramref name="scale"/> places: rounded half away from zero, as the server rounds a decimal stored in
    /// fewer places, or truncated toward zero (<paramref name="toward"/>), as it stores a decimal in an integer.
    /// </summary>
    private static ExactDecimal StoredNumber(ExactDecimal number, int scale, bool toward)
    {
        if (number.Scale <= scale)
            return number;
        var divisor = BigInteger.Pow(10, number.Scale - scale);
        var quotient = BigInteger.DivRem(number.Unscaled, divisor, out var remainder);
        if (!toward && BigInteger.Abs(remainder) * 2 >= divisor)
            quotient += number.Unscaled.Sign;
        return ExactDecimal.Of(quotient, scale);
    }

    /// <summary>Whether a number is within the type's bounds (<paramref name="typeOnly"/>'s), which an exact number type always gives.</summary>
    private static bool WithinType(ExactDecimal number, IrFacets? typeOnly) =>
        typeOnly is { Min: { } min, Max: { } max }
        && ExactDecimal.TryParse(min.Value, out var low) && ExactDecimal.TryParse(max.Value, out var high)
        && Bounds.Admits(new Bound(low, min.Inclusive), number, BoundSide.Lower) && Bounds.Admits(new Bound(high, max.Inclusive), number, BoundSide.Upper);
}
