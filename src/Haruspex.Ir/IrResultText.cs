namespace Haruspex.Ir;

/// <summary>
/// A result in words, for the summary an emitter writes beside a procedure's schema: <c>rows</c>, or <c>JSON, null when no rows
/// match</c>. It reads only the IR's own claims (the encoding, <see cref="IrResult.AbsentBecause"/> and
/// <see cref="IrResult.MissingBecause"/>), so every emitter says
/// the same thing of the same result, each in its own place (a Zod comment, a JSON Schema description).
/// </summary>
public static class IrResultText
{
    /// <summary>
    /// What a result is, and what it reads as when absent, by the reader conventions in README.md ("Results"): a FOR JSON query
    /// that matched no rows, or a statement that did not run (in a branch, or after a RETURN), whose result set is then missing
    /// altogether; or a result the config file declares may be absent, the declaration its reason.
    /// </summary>
    /// <param name="result">The result.</param>
    public static string Describe(IrResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var noRows = result.AbsentBecause.Any(r => r.Rule == IrNullRule.NoRows);
        // A not-run reason with a detail is of a declared set that SQL Server may refuse, not of a statement in a branch.
        var notRun = result.MissingBecause.Any(r => r is { Rule: IrNullRule.NotRun, Detail: null });
        var refused = result.MissingBecause.Any(r => r is { Rule: IrNullRule.NotRun, Detail: not null });
        var notInBoth = result.MissingBecause.Any(r => r.Rule == IrNullRule.NotInBoth);
        string[] whens =
        [
            .. noRows ? ["no rows match"] : Array.Empty<string>(),
            .. notRun ? ["it does not run"] : Array.Empty<string>(),
            .. refused ? ["SQL Server refuses a declared result set"] : Array.Empty<string>(),
            .. notInBoth ? ["called against the database without it"] : Array.Empty<string>(),
        ];
        var when = whens.Length == 0 ? null : "when " + string.Join(" or ", whens);
        var what = result.Encoding == IrEncoding.Rowset ? "rows" : "JSON";
        var absent = result.Encoding == IrEncoding.Rowset ? "[]" : "null";

        // A result declared to be maybe absent says so, but not why: the declaration is the reason. It may be the config file's or the
        // SQL's (haruspex.results), which the IR doesn't tell apart, so the text names neither.
        var declared = result.MissingBecause.Any(r => r.Rule == IrNullRule.Declared);
        return (when, declared) switch
        {
            (null, false) => what,
            (null, true) => $"{what}, {absent} when absent, as its declaration says",
            (_, false) => $"{what}, {absent} {when}",
            (_, true) => $"{what}, {absent} {when}, or when absent, as its declaration says",
        };
    }
}
