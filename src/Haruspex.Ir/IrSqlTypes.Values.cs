using System.Text.Json;
using System.Text.RegularExpressions;

namespace Haruspex.Ir;

/// <summary>What one read of a key of a parameter's JSON does with one value, by the SQL type it is read as.</summary>
internal static partial class IrSqlTypes
{
    /// <summary>
    /// What a <c>WITH</c> column of the type <paramref name="type"/> does with <paramref name="value"/>, JSON as <c>JSON.stringify</c> writes it. It
    /// answers for the values <see cref="IrReadWitnesses"/> gives, and for one like them; <see cref="IrReadOutcome.CantSay"/> for any other.
    /// </summary>
    /// <remarks>
    /// Observed, for every type and value it answers for, from <c>nvarchar(max)</c> and from <c>json</c>, and with <c>ANSI_WARNINGS</c> and
    /// <c>ARITHABORT</c> off: <c>KeyReadValueObservationTests</c>. A <c>datetime</c> reads a date without a time by the session's language, so
    /// nothing is said of one.
    /// </remarks>
    public static IrReadOutcome Reading(IrScalar type, string value)
    {
        if (Declared(type) is not { } read)
            return IrReadOutcome.CantSay;
        using var document = JsonDocument.Parse(value);
        var element = document.RootElement;
        var text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value,
            _ => null,
        };
        if (text is null || !text.All(char.IsAscii))
            return IrReadOutcome.CantSay;
        if (IsText(read.Name))
            return text.Length <= read.Size ? IrReadOutcome.Keeps : element.ValueKind == JsonValueKind.String ? IrReadOutcome.Changes : IrReadOutcome.Loses;
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return read.Name == "BIT" ? IrReadOutcome.Keeps : IsNumber(read.Name) || IsMoment(read.Name) || read.Name == "UNIQUEIDENTIFIER" ? IrReadOutcome.Fails : IrReadOutcome.CantSay;
        if (PlainNumber().Match(text) is { Success: true } number)
        {
            // A number of 4,000 characters, zeros before it, is read, and one of 4,001 fails.
            var zeros = number.Groups["zeros"];
            return (read.Name == "BIT" && zeros.Length > 0) || text.Length > 4000 ? IrReadOutcome.CantSay
                : ReadingNumber(read, text.Remove(zeros.Index, zeros.Length), number.Groups["whole"].Value, number.Groups["fraction"].Value.TrimEnd('0'));
        }

        if (text.Length == 0)
            return ReadingNothing(read.Name);
        if (IsoDateTime().Match(text) is { Success: true } moment)
            return ReadingMoment(read, text, moment);
        if (Guid.TryParseExact(text, "D", out _) || Guid.TryParseExact(text, "B", out _))
            return read.Name == "UNIQUEIDENTIFIER" ? IrReadOutcome.Keeps : IsNumber(read.Name) || read.Name == "BIT" || IsMoment(read.Name) ? IrReadOutcome.Fails : IrReadOutcome.CantSay;
        return read.Name == "VARBINARY" ? ReadingBytes(read.Size, text)
            : Letters().IsMatch(text) && (IsNumber(read.Name) || read.Name is "BIT" or "UNIQUEIDENTIFIER" || IsMoment(read.Name)) ? IrReadOutcome.Fails
            : IrReadOutcome.CantSay;
    }

    /// <summary>A number of at most 15 digits, or an integer's text of more, without the zeros text may write before it.</summary>
    private static IrReadOutcome ReadingNumber(SqlTypeName read, string text, string whole, string fraction)
    {
        var digits = whole == "0" ? 0 : whole.Length;
        switch (read.Name)
        {
            case "TINYINT" or "SMALLINT" or "INT" or "BIGINT":
                // Nor is one of zeros alone taken: 1.0 fails.
                if (text.Contains('.', StringComparison.Ordinal))
                    return IrReadOutcome.Fails;
                var (least, most) = IrIntegers.Range(read.Name switch { "TINYINT" => IrFormat.Uint8, "SMALLINT" => IrFormat.Int16, "INT" => IrFormat.Int32, _ => IrFormat.Int64 });
                return IrNumbers.Compare(text, least) >= 0 && IrNumbers.Compare(text, most) <= 0 ? IrReadOutcome.Keeps : IrReadOutcome.Fails;
            case "DECIMAL" when digits > read.Size - read.Scale:
                return IrReadOutcome.Fails;
            case "DECIMAL":
                return Rounded(read.Scale);

            // 14 and 5 digits before the point are within their ranges, and one more may be.
            case "MONEY" when digits <= 14:
            case "SMALLMONEY" when digits <= 5:
                return Rounded(4);
            case "MONEY" when digits > 15:
            case "SMALLMONEY" when digits > 6:
                return IrReadOutcome.Fails;
            case "REAL" when fraction.Length == 0 && digits <= 7:
                return IrReadOutcome.Keeps;
            case "REAL" when fraction == "5" && digits <= 6:
                return IrReadOutcome.Keeps;
            case "REAL" when text is "0.1" or "16777217":
                return IrReadOutcome.Changes;
            case "FLOAT" when digits + fraction.Length <= 15:
                return IrReadOutcome.Keeps;
            case "FLOAT" when text == "9007199254740993":
                return IrReadOutcome.Changes;
            case "UNIQUEIDENTIFIER":
                return IrReadOutcome.Fails;
            case "BIT" when !text.Contains('.', StringComparison.Ordinal):
                return text is "0" or "1" ? IrReadOutcome.Keeps : IrReadOutcome.Changes;
            default:
                return IrReadOutcome.CantSay;
        }

        // One of nines alone may round to a digit more than the type has.
        IrReadOutcome Rounded(int scale) => fraction.Length <= scale ? IrReadOutcome.Keeps : whole.All(d => d == '9') ? IrReadOutcome.CantSay : IrReadOutcome.Changes;
    }

    private static IrReadOutcome ReadingNothing(string name) => name switch
    {
        "DECIMAL" or "UNIQUEIDENTIFIER" => IrReadOutcome.Fails,
        _ when IsNumber(name) || name == "BIT" || IsMoment(name) => IrReadOutcome.MakesUp,
        _ => IrReadOutcome.CantSay,
    };

    private static IrReadOutcome ReadingMoment(SqlTypeName read, string text, Match moment)
    {
        if (IsNumber(read.Name) || read.Name is "BIT" or "UNIQUEIDENTIFIER")
            return IrReadOutcome.Fails;
        var (date, time, offset) = (moment.Groups["date"].Success, moment.Groups["time"].Success, moment.Groups["offset"].Success);
        var places = moment.Groups["places"].Length;
        return read.Name switch
        {
            "DATETIME" or "SMALLDATETIME" when text == "0001-01-01" => IrReadOutcome.Fails,
            "DATETIME" when date && time && !offset && places is > 0 and <= 3 => IrReadOutcome.Keeps,
            "DATE" when date => time ? IrReadOutcome.Changes : IrReadOutcome.Keeps,
            "TIME" when time => date || offset || places > read.Size ? IrReadOutcome.Changes : IrReadOutcome.Keeps,
            "DATETIME2" when date => offset || places > read.Size ? IrReadOutcome.Changes : IrReadOutcome.Keeps,
            "DATETIMEOFFSET" when date => places > read.Size ? IrReadOutcome.Changes : IrReadOutcome.Keeps,
            _ => IrReadOutcome.CantSay,
        };
    }

    /// <summary>Base64, whose bytes past the type's length fail the read. .NET passes over a space or a new line in it, and SQL Server doesn't always.</summary>
    private static IrReadOutcome ReadingBytes(int size, string text)
    {
        if (text.Any(char.IsWhiteSpace))
            return IrReadOutcome.CantSay;
        var bytes = new byte[text.Length];
        return Convert.TryFromBase64String(text, bytes, out var written) ? written <= size ? IrReadOutcome.Keeps : IrReadOutcome.Fails : IrReadOutcome.CantSay;
    }

    /// <summary>Whether a type is a number, a <c>bit</c> not being one.</summary>
    private static bool IsNumber(string name) => Array.IndexOf(Integers, name) >= 0 || IsMoney(name) || name is "DECIMAL" or "REAL" or "FLOAT";

    private static bool IsMoment(string name) => name is "DATE" or "TIME" or "DATETIME" or "SMALLDATETIME" or "DATETIME2" or "DATETIMEOFFSET";

    [GeneratedRegex(@"^-?(?<zeros>0*)(?<whole>0|[1-9][0-9]*)(\.(?<fraction>[0-9]+))?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex PlainNumber();

    [GeneratedRegex(@"^((?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})(T(?=.)|\z))?((?<time>[0-9]{2}:[0-9]{2}:[0-9]{2})(\.(?<places>[0-9]{1,7}))?(?<offset>[+-][0-9]{2}:[0-9]{2})?)?\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex IsoDateTime();

    /// <summary>Text of the letters <see cref="IrReadWitnesses"/> writes, which no number, date or GUID is written with.</summary>
    [GeneratedRegex(@"^(x+|A+={0,2})\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Letters();
}
