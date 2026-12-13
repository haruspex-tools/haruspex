namespace Haruspex.Emit.Mssql.Planning;

/// <summary>
/// What a function does to a value before it binds it, and to what comes back: the helpers it calls, which the printer writes.
/// </summary>
/// <remarks>
/// The driver writes a decimal as <c>Math.round(value * 10 ** scale)</c>, a double, so one of more digits than a double holds would arrive
/// as another number (docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md). It reads text sent to its date types in the
/// process's time zone, and sends only milliseconds of it
/// (docs/decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md).
/// </remarks>
internal enum Conversion
{
    /// <summary>The value is bound as it is, and what comes back is read as it is.</summary>
    None,

    /// <summary>The number as decimal text, which the server converts exactly; what comes back is text too.</summary>
    Text,

    /// <summary>
    /// The number as the 8 bytes a <c>money</c> is: an <c>OUTPUT</c> parameter bound as text would come back cut to two places
    /// (observed: <c>MssqlDriverObservationTests.A_money_output_parameter_comes_back_cut_as_text_and_whole_as_its_bytes</c>).
    /// </summary>
    MoneyBytes,

    /// <summary>
    /// The ISO 8601 text of a date or time as a <c>Date</c> that the driver writes as that clock time, whatever the process's time zone and
    /// the pool's <c>useUTC</c>; what comes back is the <c>Date</c> a result set's column gives, read as it is.
    /// </summary>
    ClockTime,
}
