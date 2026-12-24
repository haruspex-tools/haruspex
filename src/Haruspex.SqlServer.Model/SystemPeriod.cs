namespace Haruspex.SqlServer.Model;

/// <summary>A temporal table's period (<c>PERIOD FOR SYSTEM_TIME (valid_from, valid_to)</c>).</summary>
/// <param name="Start">The column declared <c>GENERATED ALWAYS AS ROW START</c>.</param>
/// <param name="End">The column declared <c>GENERATED ALWAYS AS ROW END</c>.</param>
/// <param name="IsVersioned">Whether the statement turns system versioning on, and so makes a history table too.</param>
/// <param name="History">The history table, where the statement names it.</param>
public sealed record SystemPeriod(string Start, string End, bool IsVersioned, ObjectName? History);
