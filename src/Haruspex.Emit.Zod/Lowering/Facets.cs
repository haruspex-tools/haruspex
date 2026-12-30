using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Zod.Model.ZodExpression;

namespace Haruspex.Emit.Zod.Lowering;

/// <summary>
/// Strings and numbers lowered with every fact the IR carries about them, as Zod checks: lengths, bounds, steps and value
/// sets. "Claim everything the database guarantees": each check here is a guarantee the IR states, and each one
/// that is left out says why in a comment, because the target cannot hold it exactly.
/// </summary>
/// <remarks>
/// <para><b>Numbers are doubles.</b> <c>JSON.parse</c> rounds a decimal to the nearest double, and rounding never
/// reverses an order, so a value at most a bound parses to a double at most the bound's double: an inclusive bound
/// is always safe. An exclusive one is not, because a value inside it but close to it can round onto it. So <c>.gt</c> and
/// <c>.lt</c> are used only for integers within 2^53, where nothing rounds; any other exclusive bound becomes the
/// inclusive one at the type's step (<c>&lt; 100</c> on <c>decimal(5,2)</c> is <c>.max(99.99)</c>), which says the
/// same of the stored values.</para>
/// <para><b>Steps.</b> <c>decimal(p, s)</c> is <c>.multipleOf(1e-s)</c>. Zod 4.6.7 tests a step by the ratio of the
/// value to the step with a relative tolerance of 4 ε, which the error of parsing both cannot exceed, so it never
/// rejects a true multiple: <c>tests/emit-check/src/multiple-of.mjs</c> checks over a million decimal strings of
/// every precision and scale, including 0.07, 1.1 and 123.45 (a one-off sweep of ten million found none either),
/// and the differential tests run every seeded JSON result through the generated schemas.
/// Past about 2^50 steps the tolerance exceeds half a step and the check accepts anything, which is weaker, never
/// wrong. That is so of what is read. Of what is sent it would be wrong: the tolerance takes a value with a place too many, which the
/// server rounds without an error (1.0500000000000003 to <c>decimal(5,2)</c>). So a decimal sent, as a parameter, a table-valued
/// parameter's column or a parameter's JSON, has its step checked exactly, on the digits of the text its double writes
/// (<see cref="MultipleOfStep"/>): docs/decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md.</para>
/// <para><b>Rowsets.</b> The mssql (tedious) driver builds a decimal or money value as a double from its integer
/// parts and divides by a power of ten. That is the nearest double only while the integer fits in 2^53 (precision
/// 15 or less); beyond it the double may land a little past a bound, so for wider types bounds and values are
/// left out of rowsets. The step is kept whatever the precision, because the driver's value passes it wherever the check
/// can refuse anything. While the integer is below 2^53 and the scale is 22 or less, the driver divides two exact doubles, so
/// its value is the double <c>JSON.parse</c> gives, which the sweep covers. Past 2^53 the ratio to the step is so large that
/// Zod's tolerance accepts every value. Only a scale above 22 adds a rounding, since 10^s is then not a double, and
/// <c>multiple-of.mjs</c> divides as the driver does at each such scale. The exact check would refuse some of those, so it is
/// never written on a row. The differential tests hand rowset values to the
/// schemas as SqlClient reads them, converted to the nearest double, not through the driver's arithmetic.</para>
/// <para><b>Bigints in rowsets.</b> A bigint arrives as the string of its digits (observed:
/// <c>MssqlDriverObservationTests.A_rowset_bigint_arrives_as_the_text_of_its_digits</c>), so it is checked as text: digits in the
/// form the driver writes them, then its range, the type's or a CHECK's, compared as a JavaScript <c>bigint</c>, which holds every
/// value exactly (<see cref="BigIntText"/>).</para>
/// <para><b>Strings.</b> This is of a string read; one sent is held to its length as the server counts it
/// (<see cref="AtMost"/>). Zod counts a string's length in code points; <c>nvarchar(n)</c> counts UTF-16 code units, of which a
/// code point is one or two, and <c>varchar(n)</c> bytes, of which it is one in a single-byte collation and up to four in UTF-8 or
/// two in a double-byte one. So <c>n</c> is always a maximum, and a fixed length (<c>nchar(n)</c>, <c>char(n)</c>) or a minimum is
/// a minimum only of the fewest code points it can hold: <c>.length(n)</c> only in a single-byte collation (or for one code unit),
/// and otherwise <c>.min</c> of <c>n</c> divided by the most a code point takes, rounded up. A set of strings from a CHECK constraint matches under the database's collation (case, accents and
/// trailing spaces may differ), so it is a comment, never <c>z.enum</c>; only an exact set is, and a canonical one, whose values are
/// first mapped to the item they equal by the fold the IR gives (<c>z.preprocess(canonicalOf(…), z.enum([…]))</c>). Under a binary
/// collation it is exact but for trailing spaces, which <c>.regex(/^(?:a|b)\u0020*$/)</c> says exactly (the type stays
/// <c>string</c>, since TypeScript can't name "a followed by spaces").</para>
/// </remarks>
internal static partial class Facets
{
    private static readonly BigInteger SafeInteger = BigInteger.Pow(2, 53);

    /// <summary>A string, with its value set, pattern and length as checks, and a note for each fact left out or weakened.</summary>
    /// <param name="scalar">The string.</param>
    /// <param name="sent">
    /// Whether a caller sends it, in a parameter's inferred JSON: its length is then checked as the server counts it
    /// (<see cref="AtMost"/>), since a longer string is cut without an error.
    /// </param>
    public static ZodExpression String(IrScalar scalar, bool sent = false)
    {
        var facets = scalar.Facets;
        if (facets?.Values is { Match: IrExactMatch } exact && exact.Items.All(i => i.IsString))
            return exact.Items.Count == 0 ? Z("never") : Z("enum", new ArrayLiteral([.. exact.Items.Select(i => new Text(i.Text))]));

        if (facets?.Values is { Match: IrCanonicalMatch { FoldName: var fold } } canonical && canonical.Items.All(i => i.IsString))
            return new Canonical(fold, [.. canonical.Items.Select(i => i.Text)]);

        var code = Z("string");
        var notes = new List<ZodNote>();
        if (facets?.Values is { Match: IrCollationMatch } set)
            notes.Add(new ZodNote($"One of {string.Join(", ", set.Items.Select(i => Quoted(i.Text)))}, as the database compares strings.", ZodCaveat.CollationValueSets));

        if (facets?.Values is { Match: IrPaddedMatch } padded && padded.Items.All(i => i.IsString))
        {
            // Trimmed again, although the IR stores them trimmed: an item's own trailing spaces would make the regex
            // require them, and a value without them is in the set ('a' = 'a ').
            var items = padded.Items.Select(i => i.Text.TrimEnd(' ')).Distinct(StringComparer.Ordinal);
            code = code.Then("regex", new PaddedValues([.. items]));
        }

        if (sent && facets?.Length is { Unit: not IrLengthUnit.CodePoints } longest)
            return WithNotes(AtMost(code, scalar, longest, inTable: false), notes);

        // Zod counts a string's length in code points (observed: ZodObservationTests), and SQL Server in UTF-16 code units or
        // bytes, of which a code point takes one or more. So the length is a maximum of code points, and a fixed length or a minimum
        // is a minimum only of the fewest code points it can hold: two emoji fill an nchar(4) (observed in the differential tests,
        // A_string_s_length_is_counted_by_the_server_in_code_units_or_bytes_and_by_zod_in_code_points). Where the fewest is the
        // length itself, the length is exact.
        var fewest = Math.Max(facets?.Length?.FewestCodePoints ?? 0, facets?.MinLength?.FewestCodePoints ?? 0);
        if (facets?.Length is { } filled && fewest == filled.Value)
        {
            code = code.Then("length", Count(filled.Value));
        }
        else
        {
            if (fewest > 0)
                code = code.Then("min", Count(fewest));
            if (facets?.Length is { } most)
                code = code.Then("max", Count(most.Value));
        }

        if (facets?.Length is { } length && LengthNote(scalar.Sql ?? "The string", length) is { } lengthNote)
            notes.Add(lengthNote);
        if (facets?.MinLength is { Value: > 1, Unit: IrLengthUnit.Utf16 } minLength)
            notes.Add(new ZodNote($"At least {minLength.Value} UTF-16 code units, which is at least {CodePoints(minLength.FewestCodePoints)}.", ZodCaveat.CodePoints));

        return WithNotes(code, notes);
    }

    /// <summary>
    /// <paramref name="code"/> refusing a string longer than <paramref name="length"/>, for one a caller sends. A length in UTF-16
    /// code units is exact, as JavaScript's <c>length</c> counts them, and so is one in bytes of UTF-8, which a <c>TextEncoder</c>
    /// counts. One in bytes of another code page is checked in code units, of which a character takes no more than it takes bytes:
    /// necessary but, outside a single-byte code page, not enough.
    /// </summary>
    /// <remarks>
    /// Not <c>.max(n)</c>: Zod 4.6.7 counts a string's length in code points, so a character outside the Basic Multilingual Plane
    /// counts once, where SQL Server counts two code units, and a value of <c>n</c> code points but more code units would pass
    /// and be cut short (<c>ParameterAcceptanceTests</c>, <c>MssqlFunctionTests</c>).
    /// </remarks>
    /// <param name="code">The string's schema.</param>
    /// <param name="scalar">The string, whose type the error names.</param>
    /// <param name="length">Its length.</param>
    /// <param name="inTable">Whether it is a column of a table-valued parameter's row, which the server refuses rather than cuts.</param>
    public static ZodExpression AtMost(ZodExpression code, IrScalar scalar, IrLength length, bool inTable)
    {
        var n = length.Value.ToString(CultureInfo.InvariantCulture);
        var loses = $"which {TooLong(scalar, length, inTable)}";
        return length is { Unit: IrLengthUnit.Bytes, Encoding: IrByteEncoding.Utf8 }
            ? code.Then("refine", new Utf8BytesAtMost(length.Value), Error($"More than {n} bytes of UTF-8, {loses}"))
            : code.Then("refine", new UnitsAtMost(length.Value), Error($"More than {n} UTF-16 code units, {loses}"));
    }

    /// <summary>What becomes of text longer than <paramref name="length"/>: cut by a type, refused in a table's column, and read as NULL by <c>JSON_VALUE</c>, whose limit is the engine's.</summary>
    private static string TooLong(IrScalar scalar, IrLength length, bool inTable) =>
        length.From is { Kind: IrFactSourceKind.Engine } engine ? $"{engine.Ref} reads as NULL"
        : $"{scalar.Sql ?? "the string"} {(inTable ? "doesn't hold" : "would cut short")}";

    private static ObjectLiteral Error(string message) => new([new ZodProperty("error", new Text(message))]);

    /// <summary><paramref name="number"/> refusing a number whose text is longer than what the procedure reads it as keeps, which the error names.</summary>
    public static ZodExpression TextAtMost(ZodExpression number, IrTextLimit limit) => number is Noted noted
        ? new Noted(TextAtMost(noted.Expression, limit), noted.Note)
        : number.Then("refine", new TextAtMost(limit.Most), Error($"A number of more than {limit.Most.ToString(CultureInfo.InvariantCulture)} characters, which {limit.Text.Sql ?? "its text"} doesn't keep whole"));

    /// <summary><paramref name="code"/> with its notes, which its reader meets in the order given.</summary>
    private static ZodExpression WithNotes(ZodExpression code, IEnumerable<ZodNote> notes) =>
        notes.Reverse().Aggregate(code, (inner, note) => new Noted(inner, note));

    /// <summary>
    /// Why a length isn't exact in code points, when it isn't: a fixed length in UTF-16 code units, of which a code point may take
    /// two, or one in bytes of a collation that takes more than one byte a character, or isn't known: none is declared, or the value is computed, and haruspex doesn't follow a computed value's. Null for an exact one: a
    /// maximum of code units, or any length in a single-byte collation or in code points.
    /// </summary>
    private static ZodNote? LengthNote(string sql, IrLength length)
    {
        if (length.IsFixed && length.FewestCodePoints == length.Value)
            return null;
        if (length.Unit == IrLengthUnit.Utf16)
        {
            return length.IsFixed
                ? new ZodNote($"{sql} is exactly {length.Value} UTF-16 code units, which is {length.FewestCodePoints} to {length.Value} code points.", ZodCaveat.CodePoints)
                : null;
        }

        if (length.Unit != IrLengthUnit.Bytes || length.Encoding == IrByteEncoding.SingleByte)
            return null;
        var counts = length.IsFixed ? $"{sql} pads to {length.Value} bytes" : $"{sql} counts bytes";
        var why = length.Encoding switch
        {
            IrByteEncoding.Utf8 => "UTF-8 takes up to four a character",
            IrByteEncoding.DoubleByte => "its double-byte collation takes up to two a character",
            _ => "its collation isn't known",
        };
        var range = length.IsFixed ? $"{length.FewestCodePoints} to {length.Value} code points" : $"at most {length.Value}";
        return new ZodNote($"{counts} and {why}, so the length is {range}.", ZodCaveat.ByteLengths);
    }

    private static string CodePoints(int count) => count == 1 ? "1 code point" : $"{Count(count).Value} code points";

    /// <summary>A number as it arrives in <paramref name="json"/> or a row, with its range, step and value set as checks.</summary>
    /// <param name="scalar">The number.</param>
    /// <param name="json">Whether it is read from JSON, rather than a row.</param>
    /// <param name="sent">Whether a caller sends it: a parameter, a table-valued parameter's column, or a parameter's inferred JSON.</param>
    /// <param name="declared">Whether it is JSON a caller sends as a parameter's declared content, which no result reads.</param>
    public static ZodExpression Number(IrScalar scalar, bool json, bool sent = false, bool declared = false)
    {
        // A declaration's bounds are checked beside the type's own range (z.int32()), never in its place, so they are set apart.
        var facets = scalar.Facets;
        var lower = facets?.Min is { From.Kind: IrFactSourceKind.Declared } min ? min : null;
        var upper = facets?.Max is { From.Kind: IrFactSourceKind.Declared } max ? max : null;
        if (facets is not null && (lower is not null || upper is not null))
            facets = facets with { Min = lower is null ? facets.Min : null, Max = upper is null ? facets.Max : null };
        return Stepped(Whole(Declared(Unstated(scalar, facets, json, sent, declared), lower, upper, declared), scalar, json, sent, declared), scalar, declared);
    }

    /// <summary>
    /// <paramref name="code"/> refusing a number that is no multiple of its declared step, last, after the notes: a refine that reads
    /// the text <c>JSON.stringify</c> writes and divides whole numbers (<see cref="MultipleOfStep"/>), so its verdict is the
    /// declaration's on the text the function sends, for every double. Never Zod's <c>.multipleOf</c>, which takes
    /// 1.0500000000000003 as a multiple of 0.01. Where a result shares the type, <c>JSON.parse</c> has rounded the server's text
    /// first (9007199254740993, a multiple of 3, parses to the double written 9007199254740992), so there the step is a note, not a
    /// check. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
    /// </summary>
    private static ZodExpression Stepped(ZodExpression code, IrScalar scalar, bool declared)
    {
        if (scalar.Facets?.Step is not { } step)
            return code;
        var notes = new List<ZodNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        if (!declared)
            return WithNotes(inner, [.. notes, new ZodNote($"A multiple of {step.Value}, not checked here: JSON.parse rounds the number first, so the text its double writes may not be the one sent.", ZodCaveat.Doubles)]);
        var (digits, exponent) = StepParts(step.Value);
        return WithNotes(Exactly(inner, digits, exponent, step.Value), notes);
    }

    /// <summary>
    /// <paramref name="code"/> refusing a number that is no multiple of <paramref name="digits"/> times ten to the
    /// <paramref name="exponent"/>, on the text its double writes, with an error that names the step as <paramref name="step"/>.
    /// </summary>
    private static ZodExpression Exactly(ZodExpression code, string digits, int exponent, string step) =>
        code.Then("refine", new MultipleOfStep(digits, exponent), new ObjectLiteral([new ZodProperty("error", new Text($"Not a multiple of {step}"))]));

    /// <summary>The step of a decimal of <paramref name="scale"/> places, written out: 0.01 for two, 1 for none.</summary>
    private static string Step(int scale) => scale == 0 ? "1" : "0." + new string('0', scale - 1) + "1";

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
    /// <c>.refine((value) =&gt; Number.isInteger(value))</c>, last, after the notes. That is a number the IR marks whole, wherever it
    /// is read; and a bigint read from JSON, but for one of an exact set, which lists whole numbers alone. Exact on a
    /// caller's double, since <c>JSON.stringify</c> writes a whole double as a whole number's text and any other as a fraction's;
    /// and sound on a double <c>JSON.parse</c> read, since a whole number's text reads as a whole double (or infinity, which
    /// <c>z.number()</c> refuses), so a type a result shares is refined alike. <c>.int()</c> would refuse a whole number past 2^53,
    /// which the declaration allows. Why: docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
    /// </summary>
    private static ZodExpression Whole(ZodExpression code, IrScalar scalar, bool json, bool sent, bool declared)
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
        var notes = new List<ZodNote>();
        var inner = code;
        while (inner is Noted noted)
        {
            notes.Add(noted.Note);
            inner = noted.Expression;
        }

        return WithNotes(inner.Then("refine", new WholeNumber(), new ObjectLiteral([new ZodProperty("error", new Text("Not a whole number"))])), notes);
    }

    /// <summary>A number with every fact but a declaration's bounds, which <see cref="Declared"/> adds.</summary>
    private static ZodExpression Unstated(IrScalar scalar, IrFacets? facets, bool json, bool sent, bool declared)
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

                // z.int32() checks int's own range, so where a bound is only that range, z.int32() says it and the bound
                // goes; where both bounds are tighter, z.int() and the two bounds say it all. Zod has no builder for
                // smallint's or tinyint's range.
                var ownLower = lower is { Inclusive: true, Value: "-2147483648" };
                var ownUpper = upper is { Inclusive: true, Value: "2147483647" };
                if (scalar.Format == IrFormat.Int32 && (ownLower || ownUpper))
                    return Upper(Lower(Z("int32"), ownLower ? null : lower, 0), ownUpper ? null : upper, 0);

                return Upper(Lower(Z("int"), lower, 0), upper, 0);
            }

            case IrFormat.Int64 when !json:
                // The driver delivers a bigint as the string of its digits, so its values are strings too.
                if (facets?.Values is { Match: IrExactMatch } strings && strings.Items.All(i => !i.IsString))
                    return strings.Items.Count == 0 ? Z("never") : Z("enum", new ArrayLiteral([.. strings.Items.Select(i => new Text(i.Text))]));
                return BigIntText(IntegerBound(facets?.Min, lower: true) ?? long.MinValue, IntegerBound(facets?.Max, lower: false) ?? long.MaxValue, received: true);

            case IrFormat.Int64 when sent:
            {
                // Sent, a bigint is a safe integer, which z.int() checks: a JavaScript number past 2^53 isn't the integer its caller
                // wrote, and JSON.stringify would send the one it is. A larger value is sent as the string of its digits, which the
                // inferred content allows beside it (decision 0181).
                var code = Z("int");
                code = Lower(code, facets?.Min is { } lower && BigInteger.Parse(lower.Value, CultureInfo.InvariantCulture) > -SafeInteger ? lower : null, 0, exclusiveAllowed: false);
                code = Upper(code, facets?.Max is { } upper && BigInteger.Parse(upper.Value, CultureInfo.InvariantCulture) < SafeInteger ? upper : null, 0, exclusiveAllowed: false);
                return new Noted(code, new ZodNote("A bigint sent as a JavaScript number, which holds an integer exactly only up to 2^53: send a larger one as the string of its digits.", ZodCaveat.Doubles));
            }

            case IrFormat.Int64:
            {
                var precision = new ZodNote("A bigint, exact only up to 2^53 once parsed.", ZodCaveat.Doubles);
                if (ExactNumbers(facets) is { } values)
                    return new Noted(values, precision);

                // JSON.parse reads each end of the type's range as its nearest double, -2^63 and 2^63, so inclusive bounds refuse no
                // value the server writes. A declared int64 has no bounds, and gets none: its own check ignores the format
                // (decision 0190). Whole checks that it is a whole number.
                return new Noted(Upper(Lower(Z("number"), facets?.Min, 0, exclusiveAllowed: false), facets?.Max, 0, exclusiveAllowed: false), precision);
            }

            case IrFormat.Decimal:
            {
                var digits = facets?.Digits;
                var exactInDriver = json || digits is { Precision: <= 15 };
                if (exactInDriver && ExactNumbers(facets) is { } values)
                    return values;

                var integers = digits is { Scale: 0, Precision: <= 15 };
                var code = integers ? Z("int") : Z("number");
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
                    code = sent || declared ? Exactly(code, "1", -digits.Scale, Step(digits.Scale)) : code.Then("multipleOf", new PowerOfTen(-digits.Scale));
                return exactInDriver || (facets?.Min is null && facets?.Max is null && facets?.Values is null)
                    ? code
                    : new Noted(code, new ZodNote($"The driver may round {scalar.Sql ?? "a decimal"} past its bounds in a row, so they are not checked.", ZodCaveat.DriverDecimals));
            }

            default:
                // An exact set of numbers of no format, in JSON: a declaration's enum, a number written into JSON in the SQL's text
                // (json_query('[2024]')), or a bit converted to text. Each is an exact decimal SQL Server hands on as written, so
                // JSON.parse reads a value and the literal written here as the same decimal, so to the same double, and z.literal
                // compares them exactly; the differential tests run every fixture's output through it. Not a float's: FOR JSON
                // writes one with 16 significant digits, which may not read back as its literal's double.
                if (json && scalar.Format is null && ExactNumbers(facets) is { } exact)
                    return exact;

                // Floating point, or a number of no stated format: inclusive bounds only, since an exclusive one can't
                // survive rounding (see the remarks).
                return Upper(Lower(Z("number"), facets?.Min, null, exclusiveAllowed: false), facets?.Max, null, exclusiveAllowed: false);
        }
    }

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
    private static ZodExpression Declared(ZodExpression code, IrBound? lower, IrBound? upper, bool declared)
    {
        if (lower is null && upper is null)
            return code;
        var notes = new List<ZodNote>();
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
                notes.Add(new ZodNote($"Declared {side} {bound.Value}: {value} is the {which} number JSON.stringify writes as a number {side} that.", ZodCaveat.Doubles));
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
            return (lower ? bound.Inclusive ? "min" : "gt" : bound.Inclusive ? "max" : "lt", bound.Value);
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
                return (lower ? "min" : "max", text);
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
    private static ZodNote? WideBounds(ZodExpression code, string? sql, bool sent)
    {
        var bounds = new List<(string Method, string Value)>();
        for (var link = code; link is Call call; link = call.Target)
        {
            if (call is { Method: "min" or "max", Arguments: [Number bound] })
                bounds.Insert(0, (call.Method, bound.Value));
        }

        if (bounds.All(b => Doubles.KeepsItsDigits(b.Value)))
            return null;
        var range = bounds switch
        {
            [(_, var low), (_, var high)] => sent
                ? $"runs from {low} to {high}, and the bounds checked are the least and greatest numbers JavaScript writes inside that"
                : $"runs from {low} to {high}, which JavaScript reads as the nearest doubles",
            [("min", var low)] => $"is at least {low}, " + (sent ? "and the bound checked is the least number JavaScript writes inside that" : "which JavaScript reads as the nearest double"),
            [(_, var high)] => $"is at most {high}, " + (sent ? "and the bound checked is the greatest number JavaScript writes inside that" : "which JavaScript reads as the nearest double"),
            _ => throw new InvalidOperationException("A decimal's bounds are at most a minimum and a maximum."),
        };
        return new ZodNote($"{sql ?? "The decimal"} {range}.", ZodCaveat.Doubles);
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
    public static ZodExpression BigIntText(BigInteger least, BigInteger greatest, bool received)
    {
        var range = least == long.MinValue && greatest == long.MaxValue
            ? "Outside the range of bigint"
            : $"Outside {least.ToString(CultureInfo.InvariantCulture)} to {greatest.ToString(CultureInfo.InvariantCulture)}";
        return Z("string").Then("regex", new Pattern(received ? @"(0|-?[1-9]\d{0,18})" : @"-?\d{1,19}"))
            .Then("refine", new IntegerTextRange(least.ToString(CultureInfo.InvariantCulture), greatest.ToString(CultureInfo.InvariantCulture)), new ObjectLiteral([new ZodProperty("error", new Text(range))]));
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

    /// <summary><c>z.literal([…])</c> for an exact set of numbers; null when there is none.</summary>
    private static ZodExpression? ExactNumbers(IrFacets? facets) =>
        facets?.Values is { Match: IrExactMatch } set && set.Items.All(i => !i.IsString)
            ? set.Items.Count == 0 ? Z("never") : Z("literal", new ArrayLiteral([.. set.Items.Select(i => new Number(i.Text))]))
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
    /// <param name="exclusiveAllowed">Whether <c>.gt</c> may be used for a safe integer (see the remarks).</param>
    private static ZodExpression Lower(ZodExpression code, IrBound? bound, int? scale, bool exclusiveAllowed = true) => Bound(code, bound, scale, exclusiveAllowed, lower: true);

    private static ZodExpression Upper(ZodExpression code, IrBound? bound, int? scale, bool exclusiveAllowed = true) => Bound(code, bound, scale, exclusiveAllowed, lower: false);

    private static ZodExpression Bound(ZodExpression code, IrBound? bound, int? scale, bool exclusiveAllowed, bool lower)
    {
        if (bound is null)
            return code;
        var inclusive = lower ? "min" : "max";
        if (bound.Inclusive)
            return code.Then(inclusive, new Number(bound.Value));
        if (exclusiveAllowed && scale == 0 && IsSafeInteger(bound.Value))
            return code.Then(lower ? "gt" : "lt", new Number(bound.Value));

        // The nearest value inside the bound at the type's step; without a known scale, the bound itself, inclusive,
        // which is weaker but still true.
        return code.Then(inclusive, new Number(scale is { } s && bound.InsideAt(s, lower) is { } inside ? inside : bound.Value));
    }

    private static bool IsSafeInteger(string text) =>
        BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && BigInteger.Abs(n) < SafeInteger;

    /// <summary>
    /// A binary value with its length: in a rowset the Node <c>Buffer</c> the mssql driver hands over for every binary type
    /// (<c>z.instanceof(Buffer)</c>, its length checked with <c>.check(z.maxLength(n))</c>, or <c>z.length(n)</c> when fixed); in JSON
    /// the base64 text SQL Server writes, padded and on one line (<c>z.base64()</c>), as long as <c>n</c> bytes take (four characters
    /// for every three bytes or part of three). Why: docs/decisions/0082-a-binary-value-is-a-buffer-in-a-rowset-and-base64-in-json.md.
    /// </summary>
    /// <remarks>
    /// <c>Buffer</c>, not <c>Uint8Array</c>, which a <c>Buffer</c> is: the driver refuses a plain <c>Uint8Array</c> as a parameter
    /// ("Invalid buffer"), and hands over only <c>Buffer</c>s, so a schema of either direction names what the driver deals in. It
    /// is a global of Node's, as the driver is.
    /// </remarks>
    public static ZodExpression Bytes(IrScalar scalar, bool json)
    {
        var length = scalar.Facets?.Length;
        if (json)
        {
            var code = Z("base64");
            return length is null ? code : code.Then(length.IsFixed ? "length" : "max", Count(Base64Length(length.Value)));
        }

        var buffer = Z("instanceof", new Name("Buffer"));
        return length is null ? buffer : buffer.Then("check", Z(length.IsFixed ? "length" : "maxLength", Count(length.Value)));
    }

    /// <summary>
    /// A parameter's binary value, or a table-valued parameter's column's: a <c>Buffer</c> of at most its length, fixed or not, since
    /// the server pads a shorter one to a fixed length and a longer one is cut short or refused.
    /// </summary>
    public static ZodExpression SentBytes(IrScalar scalar) => Bytes(scalar with { Facets = scalar.Facets?.Length is { IsFixed: true } length ? scalar.Facets with { Length = length with { IsFixed = false } } : scalar.Facets }, json: false);

    /// <summary>The characters base64 takes for <paramref name="bytes"/> bytes, padded: four for every three bytes or part of three.</summary>
    public static int Base64Length(int bytes) => (int)Math.Min(int.MaxValue, 4L * ((bytes + 2L) / 3));

    private static Number Count(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>A value quoted inside a note, as it would be written in code, so that spaces and quotes in it stay visible.</summary>
    private static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
}
