using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Valibot.Model.ValibotExpression;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>
/// Strings and numbers lowered with every fact the IR carries about them, as Valibot checks: lengths, bounds, steps and value
/// sets. "Claim everything the database guarantees": each check here is a guarantee the IR states, and each one
/// that is left out says why in a comment, because the target cannot hold it exactly.
/// </summary>
/// <remarks>
/// <para><b>Numbers are doubles.</b> <c>JSON.parse</c> rounds a decimal to the nearest double, and rounding never
/// reverses an order, so a value at most a bound parses to a double at most the bound's double: an inclusive bound
/// is always safe. An exclusive one is not, because a value inside it but close to it can round onto it. So <c>v.gtValue</c> and
/// <c>v.ltValue</c> are used only for integers within 2^53, where nothing rounds; any other exclusive bound becomes the
/// inclusive one at the type's step (<c>&lt; 100</c> on <c>decimal(5,2)</c> is <c>v.maxValue(99.99)</c>), which says the
/// same of the stored values. <c>v.number()</c> accepts an infinity, which <c>JSON.parse("1e400")</c> gives, so a number that
/// isn't held whole is <c>v.finite()</c> too, as Zod's <c>z.number()</c> is.</para>
/// <para><b>Steps.</b> <c>decimal(p, s)</c> is a multiple of <c>10 ** -s</c>. Valibot's <c>v.multipleOf</c> divides the doubles with
/// <c>%</c>, which refuses most true multiples of a fraction (0.07 % 0.01 isn't 0), so the step is checked by the module's
/// helper on the text the double writes, exactly (<see cref="MultipleOfStep"/>). <c>JSON.parse</c> reads a
/// decimal's text to a double whose shortest text has no more places than the decimal had, so the check never refuses a value
/// the server wrote: <c>tests/emit-check/src/multiple-of.mjs</c> checks over a million decimal strings of every precision and
/// scale. The differential tests run every seeded JSON result through the generated schemas.</para>
/// <para><b>Rowsets.</b> The mssql (tedious) driver builds a decimal or money value as a double from its integer
/// parts and divides by a power of ten. That is the nearest double only while the integer fits in 2^53 (precision
/// 15 or less); beyond it the double may land a little past a bound, so for wider types bounds and values are
/// left out of rowsets. The step is kept to a scale of 22, where 10^s is a double and the driver's quotient writes a text of no
/// more places than the scale (<c>multiple-of.mjs</c> divides as the driver does at each such scale). Past it the quotient
/// may write more, so the step is a note (decision 0197).</para>
/// <para><b>Bigints in rowsets.</b> A bigint arrives as the string of its digits (observed:
/// <c>MssqlDriverObservationTests.A_rowset_bigint_arrives_as_the_text_of_its_digits</c>), so it is checked as text: digits in the
/// form the driver writes them, then its range, the type's or a CHECK's, compared as a JavaScript <c>bigint</c>, which holds every
/// value exactly (<see cref="BigIntText"/>).</para>
/// <para><b>Strings.</b> Valibot counts a string's length in UTF-16 code units, as <c>nvarchar(n)</c> does, and its byte actions
/// count bytes of UTF-8, as <c>varchar(n)</c> in a UTF-8 collation does; in a single-byte collation a byte is a code unit. So those
/// lengths are exact, fixed ones included. In a double-byte collation, or one not declared, a character takes one byte or more,
/// so <c>n</c> is a maximum of code units, and a fixed length a minimum only of the fewest code units it can hold. A length a
/// declaration states in code points is checked on the string's code points. A set of strings from a CHECK constraint matches
/// under the database's collation (case, accents and trailing spaces may differ), so it is a comment, never <c>v.picklist</c>;
/// only an exact set is, and a canonical one, whose values are first mapped to the item they equal by the fold the IR gives
/// (<c>v.pipe(v.unknown(), v.transform(canonicalOf(…)), v.picklist([…]))</c>). Under a binary collation it is exact but for
/// trailing spaces, which <c>v.regex(/^(?:a|b)\u0020*$/)</c> says exactly (the type stays <c>string</c>, since TypeScript can't name
/// "a followed by spaces").</para>
/// </remarks>
internal static partial class Facets
{
    private static readonly BigInteger TwoToThe53 = BigInteger.Pow(2, 53);

    /// <summary>A string, with its value set, pattern and length as checks, and a note for each fact left out or weakened.</summary>
    public static ValibotExpression String(IrScalar scalar)
    {
        var facets = scalar.Facets;
        if (facets?.Values is { Match: IrExactMatch } exact && exact.Items.All(i => i.IsString))
            return exact.Items.Count == 0 ? V("never") : V("picklist", new ArrayLiteral([.. exact.Items.Select(i => new Text(i.Text))]));

        if (facets?.Values is { Match: IrCanonicalMatch { FoldName: var fold } } canonical && canonical.Items.All(i => i.IsString))
            return new Canonical(fold, [.. canonical.Items.Select(i => i.Text)]);

        ValibotExpression code = V("string");
        var notes = new List<ValibotNote>();
        if (facets?.Values is { Match: IrCollationMatch } set)
            notes.Add(new ValibotNote($"One of {string.Join(", ", set.Items.Select(i => Quoted(i.Text)))}, as the database compares strings.", ValibotCaveat.CollationValueSets));

        if (facets?.Values is { Match: IrPaddedMatch } padded && padded.Items.All(i => i.IsString))
        {
            // Trimmed again, although the IR stores them trimmed: an item's own trailing spaces would make the regex
            // require them, and a value without them is in the set ('a' = 'a ').
            var items = padded.Items.Select(i => i.Text.TrimEnd(' ')).Distinct(StringComparer.Ordinal);
            code = code.Then("regex", new PaddedValues([.. items]));
        }

        code = Lengths(code, facets?.Length, facets?.MinLength);
        if (facets?.Length is { } length && LengthNote(scalar.Sql ?? "The string", length) is { } lengthNote)
            notes.Add(lengthNote);
        return WithNotes(code, notes);
    }

    /// <summary>
    /// <paramref name="code"/> with a string's length and least length as checks. Valibot's <c>v.length</c>, <c>v.minLength</c> and
    /// <c>v.maxLength</c> count UTF-16 code units, and <c>v.bytes</c> and <c>v.maxBytes</c> bytes of UTF-8 (observed:
    /// <c>ValibotObservationTests</c>), so a length in either, or in bytes of a single-byte collation, is checked as it is, a fixed one
    /// exactly. A length in bytes of a collation whose characters may take more than one is a maximum of code units, and a fixed one
    /// a minimum only of the fewest code units it can hold (<see cref="IrLength.FewestUtf16Units"/>). A length in code points, which
    /// only a declaration states, is checked on the code points (<see cref="CodePoints"/>), and so is a minimum in them, but for one
    /// beside a length in bytes of a single-byte collation, whose code points are its code units.
    /// </summary>
    private static ValibotExpression Lengths(ValibotExpression code, IrLength? length, IrMinLength? least)
    {
        // In a single-byte collation a code point is one code unit, so a minimum in either is one of code units.
        var inUnits = least is { Unit: IrLengthUnit.Utf16 } || length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.SingleByte };
        var fewest = inUnits ? least?.Value ?? 0 : 0;
        var exactUnits = length is { Unit: IrLengthUnit.Utf16 } or { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.SingleByte };
        if (length is { IsFixed: true } && exactUnits && fewest <= length.Value)
            return code.Then("length", Count(length.Value));

        var utf8 = length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Utf8 };
        if (length is { IsFixed: true, Unit: not IrLengthUnit.CodePoints } && !exactUnits && !utf8)
            fewest = Math.Max(fewest, length.FewestUtf16Units);
        if (fewest > 0)
            code = code.Then("minLength", Count(fewest));
        if (least is { Unit: IrLengthUnit.CodePoints } && !inUnits)
            code = code.Then("check", new CodePoints(least.Value, Most: false), new Text($"Fewer than {Count(least.Value).Value} code points"));

        switch (length)
        {
            case null:
                return code;
            case { Unit: IrLengthUnit.CodePoints }:
                code = code.Then("check", new CodePoints(length.Value, Most: true), new Text($"More than {Count(length.Value).Value} code points"));
                return length.IsFixed ? code.Then("check", new CodePoints(length.Value, Most: false), new Text($"Fewer than {Count(length.Value).Value} code points")) : code;
            case { IsFixed: true } when utf8:
                return code.Then("bytes", Count(length.Value));
            case { } when utf8:
                return code.Then("maxBytes", Count(length.Value));
            default:
                return code.Then("maxLength", Count(length.Value));
        }
    }

    /// <summary><paramref name="number"/> refusing a number whose text is longer than what the procedure reads it as keeps, which the error names.</summary>
    public static ValibotExpression TextAtMost(ValibotExpression number, IrTextLimit limit) => number is Noted noted
        ? new Noted(TextAtMost(noted.Expression, limit), noted.Note)
        : number.Then("check", new TextAtMost(limit.Most), new Text($"A number of more than {limit.Most.ToString(CultureInfo.InvariantCulture)} characters, which {limit.Text.Sql ?? "its text"} doesn't keep whole"));

    /// <summary><paramref name="code"/> with its notes, which its reader meets in the order given.</summary>
    private static ValibotExpression WithNotes(ValibotExpression code, IEnumerable<ValibotNote> notes) =>
        notes.Reverse().Aggregate(code, (inner, note) => new Noted(inner, note));

    /// <summary>
    /// Why a length isn't exact in code units, when it isn't: one in bytes of a collation whose characters may take more than one
    /// byte that isn't UTF-8, which Valibot counts, or one whose collation isn't known: none is declared, or the value is computed, and haruspex doesn't follow a computed value's. Null for an exact one.
    /// </summary>
    private static ValibotNote? LengthNote(string sql, IrLength length)
    {
        // A fixed length whose fewest units are its bytes is exact in units too, as char(1)'s is: no note.
        if (length.Unit != IrLengthUnit.Bytes || length.Encoding is IrByteEncoding.SingleByte or IrByteEncoding.Utf8 || (length.IsFixed && length.FewestUtf16Units == length.Value))
            return null;
        var counts = length.IsFixed ? $"{sql} pads to {length.Value} bytes" : $"{sql} counts bytes";
        var why = length.Encoding == IrByteEncoding.DoubleByte ? "its double-byte collation takes up to two a character" : "its collation isn't known";
        var range = length.IsFixed ? $"{length.FewestUtf16Units} to {Units(length.Value)}" : $"at most {Units(length.Value)}";
        return new ValibotNote($"{counts} and {why}, so the length is {range}.", ValibotCaveat.ByteLengths);
    }

    private static string Units(int count) => count == 1 ? "1 UTF-16 code unit" : $"{count.ToString(CultureInfo.InvariantCulture)} UTF-16 code units";

    /// <summary>A number as it arrives in <paramref name="json"/> or a row, with its range, step and value set as checks.</summary>
    /// <param name="scalar">The number.</param>
    /// <param name="json">Whether it is read from JSON, rather than a row.</param>
    /// <param name="sent">Whether it is JSON a caller sends as a parameter's inferred content.</param>
    /// <param name="declared">Whether it is JSON a caller sends as a parameter's declared content, which no result reads.</param>
    public static ValibotExpression Number(IrScalar scalar, bool json, bool sent = false, bool declared = false)
    {
        // A declaration's bounds are checked beside the type's own range, never in its place, so they are set apart.
        var facets = scalar.Facets;
        var lower = facets?.Min is { From.Kind: IrFactSourceKind.Declared } min ? min : null;
        var upper = facets?.Max is { From.Kind: IrFactSourceKind.Declared } max ? max : null;
        if (facets is not null && (lower is not null || upper is not null))
            facets = facets with { Min = lower is null ? facets.Min : null, Max = upper is null ? facets.Max : null };
        return Stepped(Whole(Declared(Unstated(scalar, facets, json, sent, declared), lower, upper, declared), scalar, json, sent, declared), scalar, declared);
    }

    /// <summary>
    /// <paramref name="code"/> refusing a number that is no multiple of its declared step, last, after the notes: a check that reads
    /// the text <c>JSON.stringify</c> writes and divides whole numbers (<see cref="MultipleOfStep"/>), so its verdict is the
    /// declaration's on the text the function sends, for every double. Never Valibot's <c>v.multipleOf</c>, which divides the
    /// doubles with <c>%</c>. Where a result shares the type, <c>JSON.parse</c> has rounded the server's text
    /// first (9007199254740993, a multiple of 3, parses to the double written 9007199254740992), so there the step is a note, not a
    /// check. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
    /// </summary>
    private static ValibotExpression Stepped(ValibotExpression code, IrScalar scalar, bool declared)
    {
        if (scalar.Facets?.Step is not { } step)
            return code;
        var notes = new List<ValibotNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        if (!declared)
            return WithNotes(inner, [.. notes, new ValibotNote($"A multiple of {step.Value}, not checked here: JSON.parse rounds the number first, so the text its double writes may not be the one sent.", ValibotCaveat.Doubles)]);
        var (digits, exponent) = StepParts(step.Value);
        return WithNotes(inner.Then("check", new MultipleOfStep(digits, exponent), new Text($"Not a multiple of {step.Value}")), notes);
    }

    /// <summary>A step's exact decimal text as its significant digits, with no trailing zero, and the power of ten after them.</summary>
    private static (string Digits, int Exponent) StepParts(string step)
    {
        var point = step.IndexOf('.', StringComparison.Ordinal);
        var digits = (point < 0 ? step : step[..point] + step[(point + 1)..]).TrimStart('0');
        var exponent = point < 0 ? 0 : -(step.Length - point - 1);
        var significant = digits.TrimEnd('0');
        return (significant, exponent + (digits.Length - significant.Length));
    }

    /// <summary>Whether a step is a whole number, so that its multiples are whole too.</summary>
    private static bool WholeStep(IrStep? step) => step is not null && StepParts(step.Value).Exponent >= 0;

    /// <summary>
    /// <paramref name="code"/> refusing a fraction where the IR says the number is whole and the type doesn't already check it:
    /// <c>v.integer()</c>, which is <c>Number.isInteger</c>, last, after the notes. That is a number the IR marks whole, wherever it
    /// is read; and a bigint read from JSON, but for one of an exact set, which lists whole numbers alone. Exact on a
    /// caller's double, since <c>JSON.stringify</c> writes a whole double as a whole number's text and any other as a fraction's;
    /// and sound on a double <c>JSON.parse</c> read, since a whole number's text reads as a whole double (or infinity, which
    /// <c>v.finite()</c> refuses), so a type a result shares is checked alike. <c>v.safeInteger()</c> would refuse a whole number
    /// past 2^53, which the declaration allows. Why: docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
    /// </summary>
    private static ValibotExpression Whole(ValibotExpression code, IrScalar scalar, bool json, bool sent, bool declared)
    {
        var whole = scalar.Facets?.Whole is not null || (scalar.Format == IrFormat.Int64 && (declared || ExactNumbers(scalar.Facets) is null));
        var checkedWhole = scalar.Format switch
        {
            IrFormat.Uint8 or IrFormat.Int16 or IrFormat.Int32 => true,
            IrFormat.Int64 => !json || sent,
            IrFormat.Decimal => scalar.Facets?.Digits is { Scale: 0, Precision: <= 15 },
            _ => false,
        };
        // A declared step that is a whole number checks it already, where it is checked (Stepped).
        if (!whole || checkedWhole || (declared && WholeStep(scalar.Facets?.Step)))
            return code;
        var notes = new List<ValibotNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        return WithNotes(inner.Then("integer", new Text("Not a whole number")), notes);
    }

    /// <summary>A number with every fact but a declaration's bounds, which <see cref="Declared"/> adds.</summary>
    private static ValibotExpression Unstated(IrScalar scalar, IrFacets? facets, bool json, bool sent, bool declared)
    {
        switch (scalar.Format)
        {
            case IrFormat.Uint8 or IrFormat.Int16 or IrFormat.Int32:
            {
                if (ExactNumbers(facets) is { } values)
                    return values;
                var (min, max) = FormatRange(scalar.Format.Value);
                var lower = facets?.Min ?? new IrBound(min.ToString(CultureInfo.InvariantCulture), true, new IrFactSource(IrFactSourceKind.Type, scalar.Sql ?? IrWireNames.Of(scalar.Format.Value)));
                var upper = facets?.Max ?? new IrBound(max.ToString(CultureInfo.InvariantCulture), true, new IrFactSource(IrFactSourceKind.Type, scalar.Sql ?? IrWireNames.Of(scalar.Format.Value)));

                // Valibot has no builder for an integer type's range, so both bounds are written, the type's own where there is no
                // tighter one.
                return Upper(Lower(Integer(), lower, 0), upper, 0);
            }

            case IrFormat.Int64 when !json:
                // The driver delivers a bigint as the string of its digits, so its values are strings too.
                if (facets?.Values is { Match: IrExactMatch } strings && strings.Items.All(i => !i.IsString))
                    return strings.Items.Count == 0 ? V("never") : V("picklist", new ArrayLiteral([.. strings.Items.Select(i => new Text(i.Text))]));
                return BigIntText(IntegerBound(facets?.Min, lower: true) ?? long.MinValue, IntegerBound(facets?.Max, lower: false) ?? long.MaxValue, received: true);

            case IrFormat.Int64 when sent:
            {
                // Sent, a bigint is a safe integer, which v.safeInteger() checks: a JavaScript number past 2^53 isn't the integer its caller
                // wrote, and JSON.stringify would send the one it is. A larger value is sent as the string of its digits, which the
                // inferred content allows beside it (decision 0181).
                var code = SafeInteger();
                code = Lower(code, facets?.Min is { } lower && BigInteger.Parse(lower.Value, CultureInfo.InvariantCulture) > -TwoToThe53 ? lower : null, 0, exclusiveAllowed: false);
                code = Upper(code, facets?.Max is { } upper && BigInteger.Parse(upper.Value, CultureInfo.InvariantCulture) < TwoToThe53 ? upper : null, 0, exclusiveAllowed: false);
                return new Noted(code, new ValibotNote("A bigint sent as a JavaScript number, which holds an integer exactly only up to 2^53: send a larger one as the string of its digits.", ValibotCaveat.Doubles));
            }

            case IrFormat.Int64:
            {
                var precision = new ValibotNote("A bigint, exact only up to 2^53 once parsed.", ValibotCaveat.Doubles);
                if (ExactNumbers(facets) is { } values)
                    return new Noted(values, precision);

                // JSON.parse reads each end of the type's range as its nearest double, -2^63 and 2^63, so inclusive bounds refuse no
                // value the server writes. A declared int64 has no bounds, and gets none: its own check ignores the format
                // (decision 0190). Whole checks that it is a whole number.
                return new Noted(Upper(Lower(Finite(), facets?.Min, 0, exclusiveAllowed: false), facets?.Max, 0, exclusiveAllowed: false), precision);
            }

            case IrFormat.Decimal:
            {
                var digits = facets?.Digits;
                var exactInDriver = json || digits is { Precision: <= 15 };
                if (exactInDriver && ExactNumbers(facets) is { } values)
                    return values;

                var integers = digits is { Scale: 0, Precision: <= 15 };
                var code = integers ? SafeInteger() : Finite();
                if (exactInDriver)
                {
                    var bounded = Upper(Lower(code, facets?.Min, digits?.Scale, exclusiveAllowed: false), facets?.Max, digits?.Scale, exclusiveAllowed: false);
                    var wide = WideBounds(bounded, scalar.Sql, sent || declared);

                    // Sent, a number past the type's range by less than a double can say isn't the server's own value rounded, as it may
                    // be in a result, but one the server refuses, or makes NULL in a table type's column (decision 0204).
                    if (wide is not null && (sent || declared))
                        bounded = Upper(Lower(code, WithinReach(facets?.Min, digits?.Scale, lower: true), digits?.Scale, exclusiveAllowed: false), WithinReach(facets?.Max, digits?.Scale, lower: false), digits?.Scale, exclusiveAllowed: false);
                    code = wide is null ? bounded : new Noted(bounded, wide);
                }

                if (digits is not null && !integers)
                    code = Step(code, digits.Scale, json);
                return exactInDriver || (facets?.Min is null && facets?.Max is null && facets?.Values is null)
                    ? code
                    : new Noted(code, new ValibotNote($"The driver may round {scalar.Sql ?? "a decimal"} past its bounds in a row, so they are not checked.", ValibotCaveat.DriverDecimals));
            }

            default:
                // An exact set of numbers of no format, in JSON: a declaration's enum, a number written into JSON in the SQL's text
                // (json_query('[2024]')), or a bit converted to text. Each is an exact decimal SQL Server hands on as written, so
                // JSON.parse reads a value and the literal written here as the same decimal, so to the same double, and v.picklist
                // compares them exactly; the differential tests run every fixture's output through it. Not a float's: FOR JSON
                // writes one with 16 significant digits, which may not read back as its literal's double.
                if (json && scalar.Format is null && ExactNumbers(facets) is { } exact)
                    return exact;

                // Floating point, or a number of no stated format: inclusive bounds only, since an exclusive one can't
                // survive rounding (see the remarks).
                return Upper(Lower(Finite(), facets?.Min, null, exclusiveAllowed: false), facets?.Max, null, exclusiveAllowed: false);
        }
    }

    /// <summary>
    /// <paramref name="code"/> refusing a number that is no multiple of a decimal's step, 1e-<paramref name="scale"/>, on the text its
    /// double writes (<see cref="MultipleOfStep"/>). In a row past a scale of 22 the driver divides by a power of ten that is no
    /// double, so its quotient may write more places than the scale, and the step is a note instead
    /// (<c>docs/decisions/0197-a-valibot-module-beside-the-zod-one.md</c>). Where the noted code is a decimal's whose step is noted,
    /// the note follows the others.
    /// </summary>
    private static ValibotExpression Step(ValibotExpression code, int scale, bool json)
    {
        var step = scale == 0 ? "1" : "0." + new string('0', scale - 1) + "1";
        if (!json && scale > 22)
            return WithNotes(code, [new ValibotNote($"A multiple of {step}, not checked here: in a row the driver divides by 10^{scale.ToString(CultureInfo.InvariantCulture)}, which no double holds, so the text its value writes may have more places.", ValibotCaveat.DriverDecimals)]);
        var notes = new List<ValibotNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        return WithNotes(inner.Then("check", new MultipleOfStep("1", -scale), new Text($"Not a multiple of {step}")), notes);
    }

    /// <summary><c>v.pipe(v.number(), v.integer())</c>: a whole number, of any size; the bounds after it say which.</summary>
    private static ValibotExpression Integer() => V("number").Then("integer");

    /// <summary><c>v.pipe(v.number(), v.safeInteger())</c>: a whole number of at most 2^53 - 1 in size, as Zod's <c>z.int()</c> is.</summary>
    internal static ValibotExpression SafeInteger() => V("number").Then("safeInteger");

    /// <summary><c>v.pipe(v.number(), v.finite())</c>: any number but an infinity, as Zod's <c>z.number()</c> is.</summary>
    private static ValibotExpression Finite() => V("number").Then("finite");

    /// <summary>
    /// A declaration's bounds on <paramref name="code"/>. A caller's number, a double, is sent as the text <c>JSON.stringify</c>
    /// writes, its shortest round-trip digits, and the declaration judges that text; the text grows with the double, so each bound
    /// is exactly a least or greatest double (<see cref="OnTheGrid"/>). Where the number is instead read from JSON a result
    /// shares, <c>JSON.parse</c> rounds what the server wrote, and only the bound at its nearest double, inclusive, is sound, as for
    /// any other bound. Why: docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md.
    /// </summary>
    /// <remarks>
    /// The bound is wrapped around the schema's notes, so that it stays a method of the number and the notes read first.
    /// </remarks>
    private static ValibotExpression Declared(ValibotExpression code, IrBound? lower, IrBound? upper, bool declared)
    {
        if (lower is null && upper is null)
            return code;
        var notes = new List<ValibotNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        foreach (var (bound, isLower) in new[] { (lower, true), (upper, false) })
        {
            if (bound is null)
                continue;
            if (!declared)
            {
                inner = Bound(inner, bound, null, exclusiveAllowed: false, isLower);
                continue;
            }

            if (OnTheGrid(bound, isLower) is not var (method, value))
                continue;
            inner = inner.Then(method, new Number(value));
            if (Doubles.Rational(value) != Doubles.Rational(bound.Value))
            {
                var side = isLower ? (bound.Inclusive ? "at least" : "more than") : (bound.Inclusive ? "at most" : "less than");
                var which = isLower ? "least" : "greatest";
                notes.Add(new ValibotNote($"Declared {side} {bound.Value}: {value} is the {which} number JSON.stringify writes as a number {side} that.", ValibotCaveat.Doubles));
            }
        }

        return WithNotes(inner, notes);
    }

    /// <summary>
    /// The check a declared bound is on a caller's double: <c>.min(b)</c>, <c>.max(b)</c>, <c>.gt(b)</c> or <c>.lt(b)</c> where the
    /// double nearest <c>b</c> is written as <c>b</c>; otherwise <c>.min</c> of the least double, or <c>.max</c> of the greatest, whose
    /// shortest text the bound allows, written as that text. Null for a lower bound no double reaches, which is left unchecked.
    /// </summary>
    /// <remarks>
    /// The shortest text of a double lies in the interval of values that round to it, and those intervals are in the doubles'
    /// order, so the text grows with the double: a double is at most <c>b</c> exactly when its text is, if its text is <c>b</c> or
    /// it is not the double nearest <c>b</c>. The double nearest <c>b</c> and its two neighbours are the only ones whose text can
    /// be on either side of <c>b</c>, so the answer is among them, found by comparing their texts with <c>b</c> exactly.
    /// </remarks>
    private static (string Method, string Value)? OnTheGrid(IrBound bound, bool lower)
    {
        var nearest = double.Parse(bound.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (double.IsInfinity(nearest))
            return null;
        if (Doubles.KeepsItsDigits(bound.Value))
            return (lower ? bound.Inclusive ? "minValue" : "gtValue" : bound.Inclusive ? "maxValue" : "ltValue", bound.Value);
        var b = Doubles.Rational(bound.Value);
        double[] candidates = [Math.BitDecrement(nearest), nearest, Math.BitIncrement(nearest)];
        foreach (var candidate in lower ? candidates : candidates.Reverse())
        {
            if (double.IsInfinity(candidate))
                continue;
            var text = candidate == 0 ? "0" : Doubles.JavaScript(candidate.ToString("R", CultureInfo.InvariantCulture));
            var c = Compare(Doubles.Rational(text), b);
            var allowed = lower ? (bound.Inclusive ? c >= 0 : c > 0) : (bound.Inclusive ? c <= 0 : c < 0);
            if (allowed)
                return (lower ? "minValue" : "maxValue", text);
        }

        return null;
    }

    /// <summary>
    /// A decimal type's bound as the last number a caller may send: itself where a double is written as it, and otherwise the double
    /// inside it nearest it, as <see cref="OnTheGrid"/> finds one, so that a number passes exactly when the text it is sent as is in
    /// the type's range. Why: docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md.
    /// </summary>
    private static IrBound? WithinReach(IrBound? bound, int? scale, bool lower)
    {
        if (bound is null)
            return null;
        var inside = bound.Inclusive || scale is not { } s || bound.InsideAt(s, lower) is not { } at ? bound : bound with { Value = at, Inclusive = true };
        return Doubles.KeepsItsDigits(inside.Value) || OnTheGrid(inside, lower) is not var (_, value) ? inside : inside with { Value = value, Inclusive = true };
    }

    /// <summary>Two exact fractions compared, each its digits times a power of ten.</summary>
    private static int Compare((BigInteger Digits, int Exponent) left, (BigInteger Digits, int Exponent) right)
    {
        var shift = Math.Min(left.Exponent, right.Exponent);
        return (left.Digits * BigInteger.Pow(10, left.Exponent - shift)).CompareTo(right.Digits * BigInteger.Pow(10, right.Exponent - shift));
    }

    /// <summary>
    /// A note keeping the exact bounds, when a double can't hold them: JavaScript reads the bound as the nearest double (the
    /// printer writes it so), which is the check, but the reader of the module should still see what the database states.
    /// What is <paramref name="sent"/> is checked at the last double inside the bound instead, so there the note says that.
    /// </summary>
    private static ValibotNote? WideBounds(ValibotExpression code, string? sql, bool sent)
    {
        List<(string Method, string Value)> bounds = code is Pipe pipe
            ? [.. pipe.Steps.OfType<Call>().Where(c => c is { Function: "minValue" or "maxValue", Arguments: [ValibotExpression.Number] }).Select(c => (c.Function, ((ValibotExpression.Number)c.Arguments[0]).Value))]
            : [];
        if (bounds.All(b => Doubles.KeepsItsDigits(b.Value)))
            return null;
        var range = bounds switch
        {
            [(_, var low), (_, var high)] => sent
                ? $"runs from {low} to {high}, and the bounds checked are the least and greatest numbers JavaScript writes inside that"
                : $"runs from {low} to {high}, which JavaScript reads as the nearest doubles",
            [("minValue", var low)] => $"is at least {low}, " + (sent ? "and the bound checked is the least number JavaScript writes inside that" : "which JavaScript reads as the nearest double"),
            [(_, var high)] => $"is at most {high}, " + (sent ? "and the bound checked is the greatest number JavaScript writes inside that" : "which JavaScript reads as the nearest double"),
            _ => throw new InvalidOperationException("A decimal's bounds are at most a minimum and a maximum."),
        };
        return new ValibotNote($"{sql ?? "The decimal"} {range}.", ValibotCaveat.Doubles);
    }

    /// <summary>
    /// A <c>bigint</c> as the string of its digits, from <paramref name="least"/> to <paramref name="greatest"/>: the form a rowset
    /// hands one over in, and one of the forms a parameter takes. A pattern first, so that the range's <c>BigInt</c> is given only
    /// digits, then the range, compared as a JavaScript <c>bigint</c>, which holds every 64-bit value exactly.
    /// </summary>
    /// <param name="least">The least value, the type's own or a CHECK's.</param>
    /// <param name="greatest">The greatest value.</param>
    /// <param name="received">
    /// Whether it is text the mssql driver wrote, a JavaScript <c>bigint</c>'s <c>toString()</c>: no sign but a minus, no leading
    /// zero, never <c>-0</c> (observed: <c>MssqlDriverObservationTests.A_rowset_bigint_arrives_as_the_text_of_its_digits</c>, and of an
    /// <c>OUTPUT</c> parameter, <c>An_output_bigint_arrives_as_the_text_of_its_digits_as_a_rowset_s_does</c>). Text a
    /// caller sends may be any digits, which the driver passes on and the server reads.
    /// </param>
    public static ValibotExpression BigIntText(BigInteger least, BigInteger greatest, bool received)
    {
        var range = least == long.MinValue && greatest == long.MaxValue
            ? "Outside the range of bigint"
            : $"Outside {least.ToString(CultureInfo.InvariantCulture)} to {greatest.ToString(CultureInfo.InvariantCulture)}";
        return V("string").Then("regex", new Pattern(received ? @"(0|-?[1-9]\d{0,18})" : @"-?\d{1,19}"))
            .Then("check", new IntegerTextRange(least.ToString(CultureInfo.InvariantCulture), greatest.ToString(CultureInfo.InvariantCulture)), new Text(range));
    }

    /// <summary>
    /// The least integer a lower bound allows, or the greatest an upper one does, within a <c>bigint</c>'s range: a bound of the type
    /// or a CHECK, inclusive or not, whole or not (<c>big &gt; 2.5</c> allows 3). Null when there is none, or its text isn't a plain
    /// decimal, so that the type's range is checked instead, which is weaker but true.
    /// </summary>
    private static BigInteger? IntegerBound(IrBound? bound, bool lower)
    {
        if (bound is null || PlainDecimal().Match(bound.Value) is not { Success: true } parts)
            return null;
        var negative = parts.Groups["sign"].Value == "-";
        var whole = BigInteger.Parse(parts.Groups["whole"].Value, NumberStyles.None, CultureInfo.InvariantCulture) * (negative ? -1 : 1);
        var fractional = parts.Groups["fraction"].Value.Any(d => d != '0');

        // The floor and the ceiling of the bound's value; one step inside it when it is exclusive and whole.
        var floor = negative && fractional ? whole - 1 : whole;
        var ceiling = !negative && fractional ? whole + 1 : whole;
        var allowed = (lower, bound.Inclusive || fractional) switch
        {
            (true, true) => ceiling,
            (true, false) => whole + 1,
            (false, true) => floor,
            (false, false) => whole - 1,
        };
        return BigInteger.Clamp(allowed, long.MinValue, long.MaxValue);
    }

    [GeneratedRegex(@"^(?<sign>-?)(?<whole>\d+)(\.(?<fraction>\d*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecimal();

    /// <summary><c>v.picklist([…])</c> for an exact set of numbers; null when there is none.</summary>
    private static Call? ExactNumbers(IrFacets? facets) =>
        facets?.Values is { Match: IrExactMatch } set && set.Items.All(i => !i.IsString)
            ? set.Items.Count == 0 ? V("never") : V("picklist", new ArrayLiteral([.. set.Items.Select(i => new Number(i.Text))]))
            : null;

    private static (BigInteger Min, BigInteger Max) FormatRange(IrFormat format) => format switch
    {
        IrFormat.Uint8 => (byte.MinValue, byte.MaxValue),
        IrFormat.Int16 => (short.MinValue, short.MaxValue),
        IrFormat.Int32 => (int.MinValue, int.MaxValue),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Only a format of 32 bits or fewer has a range here."),
    };

    /// <param name="code">The schema the bound checks.</param>
    /// <param name="bound">The bound; none adds no check.</param>
    /// <param name="scale">The type's scale, for turning an exclusive bound into an inclusive one; null when unknown.</param>
    /// <param name="exclusiveAllowed">Whether <c>v.gtValue</c> may be used for a safe integer (see the remarks).</param>
    private static ValibotExpression Lower(ValibotExpression code, IrBound? bound, int? scale, bool exclusiveAllowed = true) => Bound(code, bound, scale, exclusiveAllowed, lower: true);

    private static ValibotExpression Upper(ValibotExpression code, IrBound? bound, int? scale, bool exclusiveAllowed = true) => Bound(code, bound, scale, exclusiveAllowed, lower: false);

    private static ValibotExpression Bound(ValibotExpression code, IrBound? bound, int? scale, bool exclusiveAllowed, bool lower)
    {
        if (bound is null)
            return code;
        var inclusive = lower ? "minValue" : "maxValue";
        if (bound.Inclusive)
            return code.Then(inclusive, new Number(bound.Value));
        if (exclusiveAllowed && scale == 0 && IsSafeInteger(bound.Value))
            return code.Then(lower ? "gtValue" : "ltValue", new Number(bound.Value));

        // The nearest value inside the bound at the type's step; without a known scale, the bound itself, inclusive,
        // which is weaker but still true.
        return code.Then(inclusive, new Number(scale is { } s && bound.InsideAt(s, lower) is { } inside ? inside : bound.Value));
    }

    private static bool IsSafeInteger(string text) =>
        BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && BigInteger.Abs(n) < TwoToThe53;

    /// <summary>
    /// A binary value with its length: in a rowset the Node <c>Buffer</c> the mssql driver hands over for every binary type
    /// (<c>v.instance(Buffer)</c>, its length checked with <c>v.maxLength(n)</c>, or <c>v.length(n)</c> when fixed, which read a
    /// <c>Buffer</c>'s <c>length</c>, its bytes); in JSON the base64 text SQL Server writes, padded and on one line
    /// (<c>v.base64()</c>), as long as <c>n</c> bytes take (four characters for every three bytes or part of three). Why:
    /// docs/decisions/0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md.
    /// </summary>
    /// <remarks>
    /// <c>Buffer</c>, not <c>Uint8Array</c>, which a <c>Buffer</c> is: the driver refuses a plain <c>Uint8Array</c> as a parameter
    /// ("Invalid buffer"), and hands over only <c>Buffer</c>s, so a schema of either direction names what the driver deals in. It
    /// is a global of Node's, as the driver is.
    /// </remarks>
    public static ValibotExpression Bytes(IrScalar scalar, bool json)
    {
        var length = scalar.Facets?.Length;
        if (json)
        {
            var code = V("string").Then("base64");
            return length is null ? code : code.Then(length.IsFixed ? "length" : "maxLength", Count(Base64Length(length.Value)));
        }

        ValibotExpression buffer = V("instance", new Name("Buffer"));
        return length is null ? buffer : buffer.Then(length.IsFixed ? "length" : "maxLength", Count(length.Value));
    }

    /// <summary>
    /// A parameter's binary value, or a table-valued parameter's column's: a <c>Buffer</c> of at most its length, fixed or not, since
    /// the server pads a shorter one to a fixed length and a longer one is cut short or refused.
    /// </summary>
    public static ValibotExpression SentBytes(IrScalar scalar) => Bytes(scalar with { Facets = scalar.Facets?.Length is { IsFixed: true } length ? scalar.Facets with { Length = length with { IsFixed = false } } : scalar.Facets }, json: false);

    /// <summary>The characters base64 takes for <paramref name="bytes"/> bytes, padded: four for every three bytes or part of three.</summary>
    public static int Base64Length(int bytes) => (int)Math.Min(int.MaxValue, 4L * ((bytes + 2L) / 3));

    private static Number Count(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>A value quoted inside a note, as it would be written in code, so that spaces and quotes in it stay visible.</summary>
    private static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
}
