using System.Globalization;
using Haruspex.Ir;

namespace Haruspex.Emit.Mssql.Planning;

/// <summary>
/// The driver's type a parameter is sent as, from what the IR says of its type alone: its kind, format and facets. Sending the
/// declared type keeps the driver from choosing one by the JavaScript value (a number as <c>int</c> or <c>float</c>), and the
/// parameters' schema has already checked the value fits it, so the server keeps it as sent (<c>ParameterAcceptanceTests</c>), but for a character
/// that the code page of a <c>char</c> or <c>varchar</c> lacks, which the schema lets through and the conversion replaces.
/// </summary>
/// <remarks>
/// A date or time is sent as text, an ISO 8601 string that SQL Server converts to the parameter's type exactly, in any session
/// (<c>docs/decisions/0055-dates-and-times-are-sent-as-iso-8601-strings.md</c>): the driver's own date types would read it in the
/// process's time zone. An <c>OUTPUT</c> one is bound as the driver's own type all the same, since as text it would come back as text,
/// which for <c>datetime</c> has no seconds: its input goes as a <c>Date</c> that no time zone moves (<see cref="Conversion.ClockTime"/>,
/// <c>docs/decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md</c>). A decimal of more than 15 digits, and <c>money</c>, is sent as text too, since the driver writes a decimal as a
/// double's whole number of its last place, which past 2^51 may not be the value's; every number of 15 digits or fewer is below it
/// (<c>docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md</c>). <c>smallmoney</c>, of 10 digits, is sent as a decimal.
/// </remarks>
internal static class DriverTypes
{
    /// <summary>The most digits of which every number is exact as the driver writes a decimal: 10^15 is below 2^51, and 10^16 isn't.</summary>
    private const int ExactDigits = 15;

    /// <summary>The greatest length of <c>nvarchar(n)</c>: the server refuses a table whose column is declared longer, but for <c>max</c> (8037).</summary>
    private const int LongestNational = 4000;

    /// <summary>The greatest <c>money</c>, which tells it from <c>decimal(19,4)</c>, whose greatest is 999999999999999.9999.</summary>
    private const string GreatestMoney = "922337203685477.5807";

    /// <summary>A decimal as text, long enough for any: a sign, a zero, a point and 38 places.</summary>
    private static readonly DriverType DecimalText = new("VarChar", ["41"]) { Conversion = Conversion.Text };

    private static readonly DriverType MoneyBytes = new("VarBinary", ["8"]) { Conversion = Conversion.MoneyBytes };

    /// <summary>
    /// The type an <c>OUTPUT</c> parameter of <paramref name="type"/> is bound as, in and back: <see cref="Of"/>'s, but for
    /// <c>money</c>, whose text comes back cut to two places, and for a date or time, whose text comes back as text.
    /// </summary>
    public static DriverType? OfOutput(IrType type) => type switch
    {
        _ when IsMoney(type) => MoneyBytes,
        IrScalar { Kind: IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } scalar => ClockTime(scalar) with { Conversion = Conversion.ClockTime },
        _ => Of(type),
    };

    /// <summary>
    /// The driver's own type for a date or time, with its scale. <c>smalldatetime</c> is <c>DateTime</c>, which holds every one of its values:
    /// with <c>useUTC</c> off the driver's <c>SmallDateTime</c> counts its days wrongly in a zone whose offset in 1900 had seconds. And
    /// <c>datetime</c> is no <c>DateTime2</c>, through which its .997 comes back as .996
    /// (<c>MssqlDriverObservationTests.A_wider_or_narrower_date_type_changes_what_an_output_parameter_holds</c>). A type not spelt as decision
    /// 0041 spells one is sent as its kind's, which holds every value its schema takes.
    /// </summary>
    private static DriverType ClockTime(IrScalar scalar) => IrDateTimes.Spelt(scalar.Sql) switch
    {
        ("date", null) => Plain("Date"),
        ("time", { } scale) => new DriverType("Time", [Count(scale)]),
        ("datetime" or "smalldatetime", null) => Plain("DateTime"),
        ("datetime2", { } scale) => new DriverType("DateTime2", [Count(scale)]),
        ("datetimeoffset", { } scale) => new DriverType("DateTimeOffset", [Count(scale)]),
        _ when scalar.Kind == IrScalarKind.Date => Plain("Date"),
        _ when scalar.Kind == IrScalarKind.Time => new DriverType("Time", ["7"]),
        _ => new DriverType(scalar.Format == IrFormat.Offset ? "DateTimeOffset" : "DateTime2", ["7"]),
    };

    private static bool IsMoney(IrType type) =>
        type is IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Decimal, Facets: { Digits: { Precision: 19, Scale: 4 }, Max.Value: GreatestMoney } };

    /// <summary>
    /// The type a column of <paramref name="type"/> in a table-valued parameter's row is sent as: <see cref="Of"/>'s, but for a <c>char</c> or <c>varchar</c>, which is
    /// sent as <c>nvarchar</c>. As its own type the driver would write it in the database's code page, whatever the column's collation is, so a character that page lacks would
    /// be lost where the column holds it. Observed: <c>A_table_row_s_text_keeps_every_character_its_column_can_hold_whatever_the_database_s_code_page</c>. Why:
    /// <c>docs/decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md</c>.
    /// </summary>
    public static DriverType? OfColumn(IrType type) => type is IrScalar { Kind: IrScalarKind.String, Facets.Length: { Unit: not IrLengthUnit.Utf16 } length }
        ? new DriverType("NVarChar", [length.Value > LongestNational ? "MAX" : Count(length.Value)])
        : Of(type);

    /// <summary>The type <paramref name="type"/>'s value is sent as; null for one whose type isn't known, which the driver chooses.</summary>
    public static DriverType? Of(IrType type) => type switch
    {
        IrScalar { Kind: IrScalarKind.String } scalar => Text(scalar.Facets?.Length),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Uint8 } => Plain("TinyInt"),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int16 } => Plain("SmallInt"),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int32 } => Plain("Int"),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Int64 } => Plain("BigInt"),
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Decimal, Facets.Digits.Precision: > ExactDigits } => DecimalText,
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Decimal, Facets.Digits: { } digits } => new DriverType("Decimal", [Count(digits.Precision), Count(digits.Scale)]),

        // A float of either width is sent as float, which the server converts to real, as an assignment does.
        IrScalar { Kind: IrScalarKind.Number, Format: IrFormat.Float } => Plain("Float"),
        IrScalar { Kind: IrScalarKind.Boolean } => Plain("Bit"),
        IrScalar { Kind: IrScalarKind.Uuid } => Plain("UniqueIdentifier"),
        IrScalar { Kind: IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime } => new DriverType("VarChar", ["MAX"]),
        IrScalar { Kind: IrScalarKind.Bytes } scalar => Bytes(scalar.Facets?.Length),
        IrJsonText => new DriverType("NVarChar", ["MAX"]),

        // XML is sent as the driver's Xml, text the server parses (observed: MssqlDriverObservationTests).
        IrScalar { Kind: IrScalarKind.Xml } => Plain("Xml"),

        // A number of no known format or digits, a table-valued parameter, or a type not modelled: the driver chooses.
        _ => null,
    };

    /// <summary>A string of its declared length and unit: UTF-16 code units are <c>nvarchar</c>, bytes <c>varchar</c>; none is <c>max</c>.</summary>
    private static DriverType Text(IrLength? length) => length switch
    {
        null => new DriverType("NVarChar", ["MAX"]),
        { Unit: IrLengthUnit.Utf16 } => new DriverType(length.IsFixed ? "NChar" : "NVarChar", [Count(length.Value)]),
        _ => new DriverType(length.IsFixed ? "Char" : "VarChar", [Count(length.Value)]),
    };

    /// <summary>
    /// A binary value of its declared length, <c>VarBinary(n)</c>, or <c>VarBinary(MAX)</c> with none. A fixed length is sent as
    /// <c>VarBinary(n)</c> too, which the server pads to it as it converts any binary value: the driver's <c>Binary</c> takes a length
    /// at run time, but its type declarations (<c>@types/mssql</c>) give it none, so <c>sql.Binary(32)</c> doesn't compile. The
    /// parameters' schema has refused a longer value, which <c>VarBinary(n)</c> would fail with error 8016 (observed in
    /// <c>MssqlDriverObservationTests</c>).
    /// </summary>
    private static DriverType Bytes(IrLength? length) => length switch
    {
        null => new DriverType("VarBinary", ["MAX"]),
        _ => new DriverType("VarBinary", [Count(length.Value)]),
    };

    private static DriverType Plain(string name) => new(name, []);

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
