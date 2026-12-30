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
    /// the IR lists it (decision 0223). In a <c>vector(n)</c> column a vector that isn't known to hold n leaves the column unknown
    /// (<see cref="Unchecked(Shape, Value)"/>).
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
        if (Unchecked(declared.Shape, value) is { } passed)
            return Value.Unknown(passed);
        if (declared.IsLiveJson || declared.Shape is not ScalarShape { BuiltIn: { } to } column)
            return declared;
        var typeOnly = ScalarFacets.TypeOnly(column.Type.Facets);
        if (value.Why is { } unknown)
        {
            summaries.Assigned.Record(unknown);
            return declared.WithNullableBecause(NullReasons.Join(declared.NullableBecause, NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.Unknown, unknown.At.ToString())])));
        }

        if (expression is not null && IsNullLiteral(expression))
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
        var set = own?.Values;
        var stored = set is null ? null : StoredSet(set, from, to, cutsPadding);

        // Every value of the set is outside the type: the write fails, or stores NULL, so it stores no value but NULL.
        if (stored is { Items.Count: 0 })
            return Value.StoredNull(because, at);
        // A fixed-length column pads what it stores, so its own facts hold of it and not the value's.
        var kept = !to.IsString && !to.IsFixedLength && own is not null && Conversions.Preserves(operand, to) ? Moved(own with { Values = null }, from, to) : typeOnly;
        var facets = (kept ?? new IrFacets()) with { Values = stored };
        return Value.Computed(column.WithFacets(facets.IsEmpty ? null : facets), because) with { MaskedBy = value.MaskedBy, Digits = IntDigits.OfType };
    }

    /// <summary>
    /// The facts of a value put unchanged in <paramref name="to"/>, less an exact length where that is a <c>varchar(n)</c> or a <c>varbinary(n)</c>: the server takes trailing spaces or
    /// zero bytes away there while the caller's <c>ANSI_PADDING</c> is off (observed: A_fixed_length_value_is_as_long_as_the_value_it_comes_from_and_no_claim_says_more).
    /// </summary>
    private static IrFacets? Moved(IrFacets? facets, ScalarType from, ScalarType to) =>
        facets is { Length: { IsFixed: true } length } && to is { IsVarying: true, IsMax: false } && (to.IsBinary || (!to.IsNational && from != to))
            ? facets with { Length = length with { IsFixed = false } }
            : facets;

    /// <summary>
    /// A value set converted to the column's type, as each item is stored (<see cref="ConvertedSet"/>, which gives the rules); null
    /// when no set is known to hold there, and empty when every item is a number outside the type. Into <c>char</c> or <c>varchar</c>
    /// only items of printable ASCII, which every code page has: another character may be stored as another (<c>N'é'</c> as
    /// <c>e</c> under a Greek collation, observed: A_character_its_code_page_lacks_is_stored_as_another), and a temporary table's
    /// code page is tempdb's, which the project doesn't give. A string stored in a varying column may lose its trailing spaces in
    /// a table variable too: in its own conversion to a <c>varchar</c> (<see cref="ConversionCuts"/>), or, where it is neither national nor of <c>max</c>, in the
    /// one that combines the rows of an INSERT's VALUES before any is converted to the column's type. A fixed-length column pads it again.
    /// </summary>
    private static IrValueSet? StoredSet(IrValueSet set, ScalarType from, ScalarType to, bool cutsPadding) =>
        ConvertedSet(set, from, to, cutsPadding || (to is { IsString: true, IsVarying: true } && (to is { IsNational: false, IsMax: false } || from is { IsString: true, IsNational: false, IsMax: false })), stored: true);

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

    /// <summary>
    /// Whether an exact number is one <paramref name="type"/> holds, by the type's own bounds, not a column's: a column's CHECK
    /// takes the place of its type's bound, and refuses a number, which stores nothing, only while it is enabled. Null for a type that
    /// gives no bounds, for which nothing is known of the number.
    /// </summary>
    private static bool? WithinType(ExactDecimal number, ScalarType type) =>
        SchemaRules.TypeFacts(ResolvedType.Of(type), collation: null) is { Min: { } min, Max: { } max }
            ? number.CompareTo(min.Value) >= 0 && number.CompareTo(max.Value) <= 0
            : null;
}
