using System.Globalization;
using Haruspex.Emit.JsonSchema.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.JsonSchema.Lowering;

/// <summary>
/// A scalar a client sends, in a table type's row, rather than one the database returns: a date or time is an ISO 8601 string of
/// exactly the form its type holds, since the server rounds a finer fraction without an error, and a <c>bigint</c> is a number
/// or the string of its digits, as the parameters' Zod takes it; a string's fixed length is a maximum, since a shorter one is padded
/// (<c>docs/decisions/0054-a-parameter-is-checked-against-its-declared-type.md</c>,
/// <c>docs/decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md</c>). Every other scalar is as a result's
/// (<see cref="Scalars"/>).
/// </summary>
/// <remarks>
/// The forms are read from the type the IR keeps (<see cref="IrScalar.Sql"/>), spelt as decision 0041 fixes, as the Zod emitter
/// reads them: the IR has no fact for a time's fraction, and its kinds don't tell <c>datetime</c> from <c>datetime2</c>. A pattern says
/// that the year is 1 or later and an offset at most 14:00, as the Zod does. Any other range is left to the server, which refuses a
/// value outside it with an error rather than changing it: a <c>datetime</c> before 1753, a <c>smalldatetime</c> outside its range, or a
/// <c>datetimeoffset</c> outside the years 1 to 9999 in UTC, of which a note tells. A type not in the list takes the result's form, with a note.
/// </remarks>
internal static class SentScalars
{
    private const string Day = @"\d{4}-\d{2}-\d{2}";
    private const string Clock = @"\d{2}:\d{2}:\d{2}";

    /// <summary>A day of year 1 or later, written without a lookahead, which not every JSON Schema validator's patterns have.</summary>
    private const string DayOfYearOne = @"(?:000[1-9]|00[1-9]\d|0[1-9]\d{2}|[1-9]\d{3})-\d{2}-\d{2}";

    /// <summary>The schema of a value of <paramref name="scalar"/> a client sends.</summary>
    public static Schema Of(IrScalar scalar) => scalar switch
    {
        { Kind: IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } => DateTime(scalar),
        { Kind: IrScalarKind.Number, Format: IrFormat.Int64 } => BigInt(scalar),

        // A fixed length is a maximum too, since a shorter value sent is padded, and a minimum a CHECK proves of what is stored is
        // the server's to refuse: as the parameters' Zod checks a string.
        { Kind: IrScalarKind.String } => Text(scalar),
        // A binary value sent shorter than a fixed length is padded, as a string is.
        { Kind: IrScalarKind.Bytes, Facets.Length: { IsFixed: true } length } => Scalars.Of(scalar with { Facets = scalar.Facets with { Length = length with { IsFixed = false } } }),
        _ => Scalars.Of(scalar),
    };

    /// <summary>
    /// The pattern of a time or a date and time as <c>FOR JSON</c> writes a value of <paramref name="scalar"/>'s type, anchored:
    /// seconds always, a fraction of exactly the type's scale or none, three digits ending in 0, 3 or 7 for <c>datetime</c>, none for
    /// <c>smalldatetime</c>, and an offset only for <c>datetimeoffset</c> (observed: <c>ForJsonObservationTests</c>). Null for a
    /// date, whose one form the result's pattern already is, and for a type not in the list.
    /// </summary>
    public static string? Written(IrScalar scalar)
    {
        var (name, scale) = Type(scalar);
        var pattern = (name, scale) switch
        {
            ("time", { } n) => Clock + Exactly(n),
            ("datetime2", { } n) => Day + "T" + Clock + Exactly(n),
            ("datetimeoffset", { } n) => Day + "T" + Clock + Exactly(n) + "(?:Z|[+-]\\d{2}:\\d{2})",
            ("datetime", null) => Day + "T" + Clock + @"(?:\.\d{2}[037])?",
            ("smalldatetime", null) => Day + @"T\d{2}:\d{2}:00",
            _ => null,
        };
        return pattern is null ? null : "^" + pattern + "$";
    }

    /// <summary>A date and time type's name and scale, as decision 0041 spells it; a null name when it isn't one.</summary>
    private static (string? Name, int? Scale) Type(IrScalar scalar) => IrDateTimes.Spelt(scalar.Sql);

    /// <summary>Exactly <paramref name="scale"/> digits of a second, or none, as <c>FOR JSON</c> writes them.</summary>
    private static string Exactly(int scale) => scale == 0 ? "" : $@"(?:\.\d{{{scale.ToString(CultureInfo.InvariantCulture)}}})?";

    private static Schema DateTime(IrScalar scalar)
    {
        var (name, scale) = Type(scalar);
        var pattern = (name, scale) switch
        {
            ("date", null) => DayOfYearOne,
            ("time", { } n) => Clock + Fraction(n),
            ("datetime2", { } n) => DayOfYearOne + "T" + Clock + Fraction(n),
            ("datetimeoffset", { } n) => DayOfYearOne + "T" + Clock + Fraction(n) + @"(?:Z|[+-](?:0\d|1[0-3]):\d{2}|[+-]14:00)",

            // Three-hundredths of a second, written .xx0, .xx3 or .xx7.
            ("datetime", null) => Day + "T" + Clock + @"(?:\.\d(?:\d[037]?)?)?",
            ("smalldatetime", null) => Day + @"T\d{2}:\d{2}:00",
            _ => null,
        };
        if (pattern is null)
            return Scalars.Of(scalar).Noted(new SchemaNote($"{scalar.Sql ?? "Its type"} isn't a type this document knows the precision of, so a finer fraction may be rounded without an error."));
        var schema = Schema.OfType("string").With(Keyword.Pattern, new SchemaValue.Text("^" + pattern + "$"));
        if (name == "date")
            schema = schema.With(Keyword.Format, new SchemaValue.Text("date"));
        var note = name == "date"
            ? "Sent as text of exactly this form, which the server converts exactly."
            : "Sent as text of exactly this form, which the server converts exactly; a finer fraction would be rounded without an error.";
        SchemaNote[] range = name == "datetimeoffset" ? [new SchemaNote("The server refuses one outside the years 1 to 9999 in UTC, which this pattern doesn't check.")] : [];
        return schema with { Notes = [.. Origins.Of(scalar), new SchemaNote(note), .. range] };
    }

    /// <summary>
    /// A <c>bigint</c>: a JSON integer in its range, or the string of its digits, which a number past 2^53 must be to arrive exactly.
    /// The pattern doesn't bound the digits' value: the driver refuses one outside the range before the server sees it (observed:
    /// A_bigint_outside_its_range_in_a_row_is_refused_by_the_driver_before_the_server_sees_it).
    /// </summary>
    private static Schema BigInt(IrScalar scalar)
    {
        var number = Scalars.Of(scalar);
        var digits = Schema.OfType("string").With(Keyword.Pattern, new SchemaValue.Text(@"^-?\d{1,19}$"));
        var either = Schema.Any.With(Keyword.AnyOf, new SchemaValue.List([new SchemaValue.Nested(number with { Notes = [] }), new SchemaValue.Nested(digits)]));
        return either with { Notes = [.. number.Notes, new SchemaNote("Or the string of its digits, as a rowset hands a bigint over, which a value past 2^53 must be to arrive exactly; the mssql driver refuses one outside the range before sending it.")] };
    }

    /// <summary>
    /// A string, whose <c>maxLength</c> counts code points: enough for a result, which can't be longer than its column, and too weak for a value
    /// sent, which can. So the note says what the column holds, and what the server does with a longer value and with a character it lacks.
    /// </summary>
    private static Schema Text(IrScalar scalar)
    {
        var length = scalar.Facets?.Length;
        var schema = Scalars.Of(scalar with { Facets = scalar.Facets is { } facets ? facets with { Length = null, MinLength = null } : null });
        var sql = scalar.Sql ?? "The string";
        if (length is not null)
            schema = schema.With(Keyword.MaxLength, length.Value);

        var n = length?.Value.ToString(CultureInfo.InvariantCulture);
        var (counts, caveat) = (length?.Unit, length?.Encoding) switch
        {
            (null, _) or (IrLengthUnit.CodePoints, _) or (_, IrByteEncoding.SingleByte) => (null, JsonSchemaCaveat.CodePoints),
            (IrLengthUnit.Utf16, _) => ($"{n} UTF-16 code units", JsonSchemaCaveat.CodePoints),
            (_, IrByteEncoding.Utf8) => ($"{n} bytes of UTF-8", JsonSchemaCaveat.ByteLengths),
            (_, IrByteEncoding.DoubleByte) => ($"{n} bytes of a double-byte code page", JsonSchemaCaveat.ByteLengths),
            _ => ($"{n} bytes, and its collation isn't declared", JsonSchemaCaveat.ByteLengths),
        };
        var notes = new List<SchemaNote>();
        if (counts is not null)
        {
            var longer = length?.Unit == IrLengthUnit.Utf16
                ? ", and the server refuses it (error 8037)."
                : ". The server refuses it, or may cut it short without an error: where only blanks are past the length, where ANSI_WARNINGS is off, or where it is sent as varchar.";
            notes.Add(new SchemaNote($"{sql} holds at most {counts}. maxLength counts code points, so a value that passes here may still be too long{longer}", caveat));
        }

        if ((sql.StartsWith("varchar", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("char", StringComparison.OrdinalIgnoreCase)) && length?.Encoding != IrByteEncoding.Utf8)
        {
            notes.Add(new SchemaNote($"{sql} holds only its collation's code page, and replaces any other character without an error{(length is null ? ", unless the collation is a UTF-8 one" : "")}."));
        }

        return schema.Noted(notes);
    }

    /// <summary>Up to <paramref name="scale"/> digits of a second, or none.</summary>
    private static string Fraction(int scale) => scale == 0 ? "" : $@"(?:\.\d{{1,{scale.ToString(CultureInfo.InvariantCulture)}}})?";

}
