using System.Globalization;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;
using static Haruspex.Emit.Valibot.Model.ValibotExpression;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>
/// A date and time parameter: an ISO 8601 string of exactly the form its type holds, with no finer fraction and no offset it
/// would drop, in its range; and a date and time in JSON, as the server writes it (<see cref="Written"/>). The string is sent as text and SQL Server converts it, exactly, in every session's language
/// (<c>docs/decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// The IR has no fact for a date's range or a time's fraction, and its kinds don't tell <c>datetime</c> from <c>datetime2</c>, so
/// these rules are read from the type the IR keeps (<see cref="IrScalar.Sql"/>), spelt as decision 0041 fixes. That is the only
/// SQL this emitter reads: a type's name from a closed list, never a statement. A type not in the list gets the kind's ISO form
/// and a note that a finer fraction may be rounded.
/// </para>
/// <para>
/// What the server does with each was observed (<c>ParameterObservationTests</c>): a finer fraction is rounded without an error,
/// <c>datetime</c> holds three-hundredths of a second (written .xx0, .xx3 or .xx7) and <c>smalldatetime</c> whole minutes, a
/// <c>datetime2</c> drops an offset and a <c>datetimeoffset</c> takes none as zero, and <c>datetime</c> reads <c>yyyy-mm-dd</c>
/// without a time in the session's date order, so the form with <c>T</c> and seconds is the one accepted. The ranges are compared
/// as text, which for strings of one fixed form is their order in time; a <c>datetimeoffset</c>'s offset is at most 14:00 either way,
/// and its instant in UTC is within the years 1 to 9999 (observed: <c>ParameterObservationTests</c>).
/// </para>
/// </remarks>
internal static class DateTimes
{
    private const string Day = @"\d{4}-\d{2}-\d{2}";
    private const string Clock = @"\d{2}:\d{2}:\d{2}";

    /// <summary>The first day of <c>date</c>, <c>datetime2</c> and <c>datetimeoffset</c>; the last any text of four year digits can name is theirs too.</summary>
    private const string FirstDay = "0001-01-01";

    /// <summary>
    /// A calendar date, leap years included: the source of Zod 4.6.7's <c>z.iso.date()</c>, as it is, so that the two modules give the
    /// same verdict (<c>ValibotParityTests</c>). Valibot's own <c>v.isoDate()</c> takes 2026-02-30.
    /// </summary>
    private const string IsoDate = @"(?:(?:\d\d[2468][048]|\d\d[13579][26]|\d\d0[48]|[02468][048]00|[13579][26]00)-02-29|\d{4}-(?:(?:0[13578]|1[02])-(?:0[1-9]|[12]\d|3[01])|(?:0[469]|11)-(?:0[1-9]|[12]\d|30)|(?:02)-(?:0[1-9]|1\d|2[0-8])))";

    /// <summary>Hours and minutes, as Zod 4.6.7 writes them.</summary>
    private const string HoursMinutes = @"(?:[01]\d|2[0-3]):[0-5]\d";

    /// <summary>
    /// A time, its seconds and their fraction optional: Zod 4.6.7's <c>z.iso.time()</c>. Valibot's <c>v.isoTime()</c> takes hours and
    /// minutes only.
    /// </summary>
    private const string IsoTime = HoursMinutes + @"(?::[0-5]\d(?:\.\d+)?)?";

    /// <summary>A time with seconds, which a time with a zone must have: Zod 4.6.7's.</summary>
    private const string IsoSeconds = HoursMinutes + @":[0-5]\d(?:\.\d+)?";

    /// <summary>
    /// A date and time without an offset, or with <c>Z</c>: Zod 4.6.7's <c>z.iso.datetime({ local: true })</c>, which takes a <c>Z</c>
    /// as well. Valibot's <c>v.isoDateTime()</c> has no seconds.
    /// </summary>
    private const string IsoLocal = IsoDate + "T(?:" + IsoSeconds + "(?:Z)|" + IsoTime + ")";

    /// <summary>A date and time with <c>Z</c> or an offset: Zod 4.6.7's <c>z.iso.datetime({ offset: true })</c>.</summary>
    private const string IsoOffset = IsoDate + "T(?:" + IsoSeconds + @"(?:Z|([+-](?:[01]\d|2[0-3]):[0-5]\d)))";

    /// <summary>The schema of a value of <paramref name="scalar"/>, a date, a time or both.</summary>
    public static ValibotExpression Of(IrScalar scalar)
    {
        var (name, scale) = Type(scalar);
        // Each form has its own error, which says what was expected: a caller who sent toISOString()'s output reads that, rather
        // than the pattern.
        return (name, scale) switch
        {
            ("date", null) => Iso(IsoDate).Then("check", new TextRange(FirstDay, null), Error("Before 0001-01-01, the earliest date")),
            ("time", { } n) => Iso(IsoTime).Then("regex", new Pattern(Clock + Fraction(n)), Error($"Expected a time({Count(n)}) such as 08:30:00, {Seconds(n)}")),
            ("datetime2", { } n) => Iso(IsoLocal).Then("regex", new Pattern(Day + "T" + Clock + Fraction(n)), Error($"Expected a datetime2({Count(n)}) such as 2026-11-16T08:30:00, {Seconds(n)} and no offset"))
                .Then("check", new TextRange(FirstDay, null), Error("Before 0001-01-01, the earliest datetime2")),
            ("datetimeoffset", { } n) => Iso(IsoOffset).Then(
                "regex",
                new Pattern(Day + "T" + Clock + Fraction(n) + @"(Z|[+-](0\d|1[0-3]):\d{2}|[+-]14:00)"),
                Error($"Expected a datetimeoffset({Count(n)}) such as 2026-11-16T08:30:00+05:30, {Seconds(n)} and an offset of at most 14:00"))
                .Then("check", new TextRange(FirstDay, null), Error("Before 0001-01-01, the earliest datetimeoffset"))
                .Then("check", new InstantInRange(), Error("Outside the years 1 to 9999 in UTC, the range of datetimeoffset")),

            // Three-hundredths of a second, which are .xx0, .xx3 and .xx7 written to three places; and 9999-12-31T23:59:59.997, the
            // greatest datetime, is the greatest value of this form, so only the least needs a check.
            ("datetime", null) => Iso(IsoLocal).Then("regex", new Pattern(Day + "T" + Clock + @"(\.\d(\d[037]?)?)?"), Error("Expected a datetime such as 2026-11-16T08:30:00.997, with no offset, in thousandths of a second that end in 0, 3 or 7"))
                .Then("check", new TextRange("1753-01-01", null), Error("Before 1753-01-01, the earliest datetime")),
            ("smalldatetime", null) => Iso(IsoLocal).Then("regex", new Pattern(Day + @"T\d{2}:\d{2}:00"), Error("Expected a smalldatetime such as 2026-11-16T08:30:00, in whole minutes, with no offset"))
                .Then("check", new TextRange("1900-01-01", "2079-06-06T23:59:00"), Error("Outside 1900-01-01 to 2079-06-06T23:59:00, the range of smalldatetime")),
            _ => Unknown(scalar),
        };
    }

    /// <summary>
    /// A date or time as <c>FOR JSON</c> and the JSON constructors write a value of <paramref name="scalar"/>'s type: seconds always,
    /// a fraction of exactly the type's scale or none (none when it is zero), three digits ending in 0, 3 or 7 for <c>datetime</c>,
    /// none for <c>smalldatetime</c>, and an offset only for <c>datetimeoffset</c>, a zero one as <c>Z</c> (observed:
    /// <c>ForJsonObservationTests.For_json_writes_each_type_exactly_so</c>; docs/ir-by-construct.md, "Scalars in JSON"). Null for a type not
    /// in the list, such as a declared result's, which has no SQL type and was written by whatever wrote its JSON.
    /// </summary>
    public static ValibotExpression? Written(IrScalar scalar)
    {
        var (name, scale) = Type(scalar);
        return (name, scale) switch
        {
            ("date", null) => Iso(IsoDate),
            ("time", { } n) => Iso(IsoTime).Then("regex", new Pattern(Clock + WrittenFraction(n))),
            ("datetime2", { } n) => Iso(IsoLocal).Then("regex", new Pattern(Day + "T" + Clock + WrittenFraction(n))),
            ("datetimeoffset", { } n) => Iso(IsoOffset).Then("regex", new Pattern(Day + "T" + Clock + WrittenFraction(n) + @"(Z|[+-]\d{2}:\d{2})")),
            ("datetime", null) => Iso(IsoLocal).Then("regex", new Pattern(Day + "T" + Clock + @"(\.\d{2}[037])?")),
            ("smalldatetime", null) => Iso(IsoLocal).Then("regex", new Pattern(Day + @"T\d{2}:\d{2}:00")),
            _ => null,
        };
    }

    /// <summary>A date and time type's name and scale, as decision 0041 spells it; a null name when it isn't one.</summary>
    private static (string? Name, int? Scale) Type(IrScalar scalar) => IrDateTimes.Spelt(scalar.Sql);

    /// <summary>A type not in the list: the kind's ISO format, whose fraction the type may round.</summary>
    private static ValibotExpression Unknown(IrScalar scalar)
    {
        var format = scalar.Kind switch
        {
            IrScalarKind.Date => Iso(IsoDate),
            IrScalarKind.Time => Iso(IsoTime),
            _ => scalar.Format == IrFormat.Offset ? Iso(IsoOffset) : Iso(IsoLocal),
        };
        return scalar.Kind == IrScalarKind.Date
            ? format
            : new Noted(format, new ValibotNote($"{scalar.Sql ?? "Its type"} isn't a type this module knows the precision of, so a finer fraction may be rounded without an error."));
    }

    /// <summary>What a type of <paramref name="scale"/> takes of a second, said: whole seconds, or at most so many digits.</summary>
    private static string Seconds(int scale) => scale == 0 ? "in whole seconds" : $"with at most {Count(scale)} digits of a second";

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Exactly <paramref name="scale"/> digits of a second, or none, as <c>FOR JSON</c> writes them.</summary>
    private static string WrittenFraction(int scale) => scale == 0 ? "" : $@"(\.\d{{{scale.ToString(CultureInfo.InvariantCulture)}}})?";

    /// <summary>Up to <paramref name="scale"/> digits of a second, or none.</summary>
    private static string Fraction(int scale) => scale == 0 ? "" : $@"(\.\d{{1,{scale.ToString(CultureInfo.InvariantCulture)}}})?";

    private static Text Error(string message) => new(message);

    /// <summary>A string of one of Zod's ISO 8601 forms: <c>v.pipe(v.string(), v.regex(/^…$/))</c>.</summary>
    internal static ValibotExpression Iso(string pattern) => V("string").Then("regex", new Pattern(pattern));

    /// <summary>A date, as Zod's <c>z.iso.date()</c> checks it.</summary>
    internal static ValibotExpression Date => Iso(IsoDate);

    /// <summary>A time, as Zod's <c>z.iso.time()</c> checks it.</summary>
    internal static ValibotExpression Time => Iso(IsoTime);

    /// <summary>A date and time with no offset, as Zod's <c>z.iso.datetime({ local: true })</c> checks it.</summary>
    internal static ValibotExpression Local => Iso(IsoLocal);

    /// <summary>A date and time with an offset, as Zod's <c>z.iso.datetime({ offset: true })</c> checks it.</summary>
    internal static ValibotExpression Offset => Iso(IsoOffset);

}
