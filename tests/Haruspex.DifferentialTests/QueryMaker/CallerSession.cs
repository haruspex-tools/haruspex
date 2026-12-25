namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The options a call's session sets. Declared, haruspex is told of the database's collation too
/// (<see cref="Inference.Collation"/>). Undeclared, haruspex takes the ones that claim least: with <c>ANSI_WARNINGS</c> and
/// <c>ARITHABORT</c> off an overflow is NULL, so nearly every sum may be NULL for that reason, and a reason it has lost beside
/// it shows in no value. Declared, those reasons go, and a column with no other is claimed never null.
/// </summary>
internal static class CallerSession
{
    /// <summary>One batch in this many declares nothing, as a project with no config file does.</summary>
    public const int UndeclaredEvery = 4;

    /// <summary>What a call's session sets, whether or not haruspex is told of it.</summary>
    public const string Set = "SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;";

    /// <summary>
    /// Whether the batch declares its callers' options. The seeds that don't aren't those over the schema written by hand
    /// (<see cref="SchemaMaker.WrittenEvery"/>), so both kinds of schema are run with the options declared.
    /// </summary>
    public static bool IsDeclaredFor(int seed) => seed % UndeclaredEvery != 1;
}
