namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The least compatibility level that has a construct, and what SQL Server does with it below that level: a function, a clause of
/// a call, a named window or a graph path aggregate. Below the level the construct is an error, never another value, so it is
/// typed wherever the level isn't known, and unknown only at a level known to lack it. A rowset function's name that the project's
/// own function has too is an ordinary call there (<see cref="Semantics.OwnRowsetFunctions"/>), and no such construct (observed:
/// Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it). Why:
/// docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md.
/// </summary>
/// <param name="Level">The least level that has it.</param>
/// <param name="Errors">The error or errors below it, as a reason writes them: <c>208</c>, <c>319 or 102</c>.</param>
/// <param name="WhenRun">
/// Whether the server meets it only when the statement runs, as a name it doesn't find (208): a procedure that holds it is created,
/// and the call fails. Otherwise the server refuses it as it compiles the statement, so no procedure, view or function holding it
/// is created.
/// </param>
internal sealed record LevelNeeded(int Level, string Errors, bool WhenRun)
{
    /// <summary>
    /// Why a construct is unknown at <paramref name="level"/>, below <see cref="Level"/>: what it needs, what gives the level, and
    /// what the server does.
    /// </summary>
    /// <param name="what">The construct, as SQL writes it: <c>OPENJSON</c>, <c>WITHIN GROUP in STRING_AGG</c>.</param>
    /// <param name="given">What gives the level: <c>the project's</c>, or the config file's setting.</param>
    /// <param name="level">The known level.</param>
    public string Reason(string what, string given, int level) => WhenRun
        ? $"{what} needs compatibility level {Level}; at {given}, {level}, SQL Server doesn't find it ({Errors}): the call fails when it runs, and a view or inline function that reads it cannot be created."
        : $"{what} needs compatibility level {Level}; at {given}, {level}, SQL Server refuses it ({Errors}), so a procedure, view or function that holds it cannot be created.";
}
