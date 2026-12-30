namespace Haruspex.SqlServer.Syntax;

/// <summary>How deep the tokens go.</summary>
/// <param name="Levels">How many levels, or the first number past <see cref="SqlDepth.Most"/>, where the count stops.</param>
/// <param name="Past">Where they pass <see cref="SqlDepth.Most"/>, and null when they don't.</param>
/// <param name="Of">What most of the levels are there, as a message names it.</param>
public readonly record struct SqlDepthFound(int Levels, (int Offset, int Line, int Column)? Past, string Of)
{
    /// <summary>What a message says of SQL that is too deep.</summary>
    public string Message =>
        $"The SQL is more than {SqlDepth.Most} levels deep here, most of them {Of}. That is a limit of haruspex's own, so that it doesn't run out of stack; SQL Server may accept the SQL. Divide the statement, or leave the script out.";
}
