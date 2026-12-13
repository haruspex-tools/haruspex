namespace Haruspex.Emit.Mssql.Planning;

/// <summary>
/// What a function does to a number before it binds it, and to what comes back: the helpers it calls, which the printer writes. The
/// driver writes a decimal as <c>Math.round(value * 10 ** scale)</c>, a double, so one of more digits than a double holds would arrive
/// as another number. Why: docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md.
/// </summary>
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
}
