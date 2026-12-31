using System.Globalization;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Ir;

namespace Haruspex.Emit.Types.Lowering;

/// <summary>
/// What a scalar's type can't say, in a sentence or two above its property: the form a string is in, where a value is read; and what
/// its declared type holds, where a caller sends it, since SQL Server may change a value outside that without an error and nothing
/// in the module refuses one.
/// </summary>
/// <remarks>
/// <para>
/// Each sentence about the server is a claim, so each says only what holds however the caller binds the value, or, of a date, when it is bound as text as the comment asks, and rests on an
/// observation that <c>docs/decisions/0205-plain-types-for-teams-that-validate-elsewhere.md</c> names. "May" is exact there: sent
/// with the declared length a long string is refused (8016), and sent as <c>max</c> it is cut short.
/// </para>
/// <para>
/// A value read has no note of its length, range or places: it is the server's, so nothing is left for its reader to do.
/// </para>
/// </remarks>
internal static class ScalarNotes
{
    /// <summary>What a value of <paramref name="scalar"/> that is read is, where its TypeScript type doesn't say; null when it does.</summary>
    public static string? Read(IrScalar scalar, bool json) => scalar.Kind switch
    {
        IrScalarKind.String => Values(scalar, "It is"),
        IrScalarKind.Uuid => "A GUID.",
        IrScalarKind.Xml => "XML text.",
        IrScalarKind.Number when scalar.Format == IrFormat.Int64 =>
            json ? "A bigint, exact only up to 2^53 once parsed." : "A bigint, as the text of its digits.",
        IrScalarKind.Bytes when json => "Binary, as base64 text.",
        IrScalarKind.Date when json => "A date, such as 2026-11-16.",
        IrScalarKind.Time when json => "A time, such as 08:30:00.",
        IrScalarKind.Datetime when json => scalar.Format switch
        {
            IrFormat.Offset => "A date and time with its offset, such as 2026-11-16T08:30:00+05:30.",
            IrFormat.Local => "A date and time without an offset, such as 2026-11-16T08:30:00.",
            _ => "A date and time.",
        },
        _ => null,
    };

    /// <summary>What <paramref name="scalar"/>, which a caller sends, holds, and what may become of a value outside it; null when its type says all of it.</summary>
    /// <param name="scalar">The scalar.</param>
    /// <param name="place">Where it is sent, which decides what has been observed of a value outside its type.</param>
    public static string? Sent(IrScalar scalar, SentPlace place) => scalar.Kind switch
    {
        IrScalarKind.String => Text(scalar, place),
        IrScalarKind.Number => Number(scalar, place),
        IrScalarKind.Bytes when scalar.Facets?.Length is { } length =>
            $"{scalar.Sql ?? "Binary"}: at most {Count(length.Value)} bytes." + CutShort(place),
        IrScalarKind.Xml => string.Equals(scalar.Sql ?? "xml", "xml", StringComparison.OrdinalIgnoreCase)
            ? "XML text, which the server refuses when it isn't well formed."
            : $"XML text, which the server refuses when it isn't well formed or its type, {scalar.Sql}, doesn't allow it.",
        IrScalarKind.Uuid => "A GUID.",
        IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime => DateTime(scalar, place),
        _ => null,
    };

    /// <summary>A set of values true only as the database compares strings, or but for trailing spaces; null for an exact one or none.</summary>
    private static string? Values(IrScalar scalar, string what) => scalar.Facets?.Values is { Match: not IrExactMatch } set && set.Items.All(i => i.IsString)
        ? $"{what} one of {string.Join(", ", set.Items.Select(i => TypeScriptText.DoubleQuoted(i.Text)))}" + (set.Match == IrValueMatch.Padded
            ? ", followed by any number of spaces."
            : ", as the database compares strings: its case, accents or trailing spaces may differ.")
        : null;

    private static string? Text(IrScalar scalar, SentPlace place)
    {
        var sql = scalar.Sql ?? "The string";
        var lines = new List<string>();
        if (scalar.Facets?.Length is { } length)
        {
            var holds = (length.Unit, length.Encoding) switch
            {
                (IrLengthUnit.Utf16, _) => "UTF-16 code units",
                (IrLengthUnit.CodePoints, _) => "code points",
                (_, IrByteEncoding.SingleByte) => "characters",
                (_, IrByteEncoding.Utf8) => "bytes of UTF-8",
                _ => "bytes of its collation's code page",
            };
            lines.Add($"{sql}: at most {Count(length.Value)} {holds}." + (place == SentPlace.Column && length is { Unit: IrLengthUnit.Bytes, Encoding: not IrByteEncoding.SingleByte } ? Cut : CutShort(place)));
        }

        // A character UTF-8 lacks there is none of; elsewhere the server takes the nearest it has, and the driver a question mark.
        if (place != SentPlace.Json && scalar.Sql is { } declared && (declared.StartsWith("varchar", StringComparison.OrdinalIgnoreCase) || declared.StartsWith("char", StringComparison.OrdinalIgnoreCase))
            && scalar.Facets?.Length?.Encoding != IrByteEncoding.Utf8)
        {
            lines.Add("A character its collation's code page lacks may be replaced without an error.");
        }

        if (Values(scalar, "The procedure expects") is { } values)
            lines.Add(values);
        return lines.Count == 0 ? null : string.Join(" ", lines);
    }

    private static string? Number(IrScalar scalar, SentPlace place)
    {
        var sql = scalar.Sql ?? "The number";
        return scalar.Format switch
        {
            IrFormat.Uint8 => Whole("0 to 255"),
            IrFormat.Int16 => Whole("-32768 to 32767"),
            IrFormat.Int32 => Whole("-2147483648 to 2147483647"),
            IrFormat.Int64 => $"{sql}: a number holds an integer exactly only up to 2^53.",

            // True whether the driver or the server brings the value to its scale, and whether the driver sends a number or text.
            IrFormat.Decimal when scalar.Facets?.Digits is { } digits =>
                $"{sql}: at most {Count(digits.Scale)} decimal {(digits.Scale == 1 ? "place" : "places")}." + Effect(place, "A value with more may lose them without an error.") + Doubles(digits.Precision, place),
            IrFormat.Float => $"{sql} is binary floating point, so a value is kept as the nearest one it holds.",
            _ => null,
        };

        string Whole(string range) => $"{sql}: a whole number, {range}." + Effect(place, "A fraction may be dropped without an error.");
    }

    /// <summary>
    /// A date and time, by the type the IR spells (<see cref="IrDateTimes.Spelt"/>); one it doesn't by its kind. What it says of a value
    /// outside the type is of one sent as text, which is how it says to send it: the driver's own type for a date, though not for a
    /// time alone, takes the same text and may store another moment. In JSON there is only the text.
    /// </summary>
    private static string DateTime(IrScalar scalar, SentPlace place) =>
        Held(scalar, place) + (scalar.Kind == IrScalarKind.Time ? "" : Effect(place, "Send it as text, not as the driver's own type, which reads it in the process's time zone and may move it without an error."));

    private static string Held(IrScalar scalar, SentPlace place) => IrDateTimes.Spelt(scalar.Sql) switch
    {
        ("date", null) => "date: text such as 2026-11-16.",
        ("time", { } n) => $"{scalar.Sql}: text such as 08:30:00, {Seconds(n)}." + Effect(place, "A finer fraction may be rounded without an error."),
        ("datetime2", { } n) => $"{scalar.Sql}: text such as 2026-11-16T08:30:00, {Seconds(n)}." + Effect(place, "A finer fraction may be rounded, and an offset dropped, without an error."),
        ("datetimeoffset", { } n) => $"{scalar.Sql}: text such as 2026-11-16T08:30:00+05:30, {Seconds(n)}." + Effect(place, "A finer fraction may be rounded, and a missing offset taken as zero, without an error."),
        ("datetime", null) => "datetime: text such as 2026-11-16T08:30:00.997, from 1753-01-01, in thousandths of a second that end in 0, 3 or 7." + Effect(place, "Any other may be rounded without an error, and an offset such as +05:30 is refused."),
        ("smalldatetime", null) => "smalldatetime: text such as 2026-11-16T08:30:00, in whole minutes, from 1900-01-01 to 2079-06-06." + Effect(place, "Seconds may be rounded without an error, and an offset such as +05:30 is refused."),
        _ => Read(scalar, json: true) ?? "",
    };

    /// <summary>
    /// What may become of a value outside the type on its way to the server, as a parameter or in a table-valued parameter's row. What
    /// becomes of one in a parameter's JSON is the procedure's to decide.
    /// </summary>
    private static string Effect(SentPlace place, string effect) => place == SentPlace.Json ? "" : " " + effect;

    private const string Cut = " A longer value may be cut short without an error.";

    /// <summary>
    /// What may become of a value too long, which a parameter of its own may cut. In a table-valued parameter's row the column's length is declared with the table, and a value of more
    /// units fails the call (8037). Text that takes more bytes in the column's collation than as it was sent is converted after that, and may be cut
    /// (<c>docs/decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md</c>).
    /// </summary>
    private static string CutShort(SentPlace place) => place == SentPlace.Parameter ? Cut : "";

    /// <summary>
    /// What a decimal of more digits than a double is sure to keep may lose: some wherever it is sent, since a number is a double before
    /// anything sends it, and more where the driver writes it, which multiplies by the scale as a double and changes even 0.1
    /// (<c>docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md</c>).
    /// </summary>
    private static string Doubles(int precision, SentPlace place) => precision > ExactDigits
        ? $" It holds {Count(precision)} digits, and a JavaScript number is sure to keep only {Count(ExactDigits)}."
            + Effect(place, "Send it as text with no exponent: the driver's own type for it may change the number without an error.")
        : "";

    /// <summary>The digits of which a double keeps every one, and the driver sends every one.</summary>
    private const int ExactDigits = 15;

    /// <summary>
    /// What <paramref name="type"/>, of an <c>OUTPUT</c> parameter whose comment says to send it as text, comes back as, since it comes back
    /// as what it is bound as; null for one whose comment doesn't.
    /// </summary>
    public static string? Output(IrType type) => type switch
    {
        IrScalar { Kind: IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } =>
            "A Date only where the parameter is bound as the driver's own type: bound as text, it comes back as text, which for datetime and smalldatetime has no seconds.",
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Decimal, Facets.Digits.Precision: > ExactDigits } =>
            "A number only where the parameter is bound as the driver's own type: bound as text, it comes back as text, which for money has only two places.",
        _ => null,
    };

    private static string Seconds(int scale) => scale == 0 ? "in whole seconds" : $"with at most {Count(scale)} {(scale == 1 ? "digit" : "digits")} of a second";

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
