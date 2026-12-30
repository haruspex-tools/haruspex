using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A memo of how wide the characters of each subquery's one column are, for whatever cuts the string the subquery gives: typing the
/// subquery again for that would double the work at each level of nesting. The question is the subquery and what its scope says of the
/// names in it: how they are bound, what each source and named relation holds, the state and the <c>OUTPUT</c> read. What a condition
/// proves is no part of it, nor what the value is read for, such as text written as JSON: neither changes a string's collation or whether
/// a value is a string. So an answer is a function of the question, whichever read asked it first.
/// </summary>
internal sealed class SubqueryWidths
{
    /// <summary>Each subquery's answers, one for each scope it was read in that says something else of the names: few, as each pass over a loop adds one.</summary>
    private readonly Dictionary<ScalarSubquery, List<(ReadScope Scope, CharacterWidths Widths)>> answers = new(ReferenceEqualityComparer.Instance);

    /// <summary>The answer kept for a subquery read in <paramref name="scope"/>; null when there is none yet.</summary>
    public CharacterWidths? Of(ScalarSubquery subquery, ReadScope scope) =>
        answers.TryGetValue(subquery, out var kept) ? kept.Find(k => SaysTheSame(k.Scope, scope)).Widths : null;

    /// <summary>Keeps the answer for a subquery read in <paramref name="scope"/>, unless there is one, which is the same.</summary>
    public void Keep(ScalarSubquery subquery, ReadScope scope, CharacterWidths widths)
    {
        if (!answers.TryGetValue(subquery, out var kept))
            answers[subquery] = kept = [];
        if (!kept.Exists(k => SaysTheSame(k.Scope, scope)))
            kept.Add((scope, widths));
    }

    /// <summary>Whether two scopes say the same of the names in a query, told by identity: scopes made from one another share what they don't change.</summary>
    private static bool SaysTheSame(ReadScope one, ReadScope other) =>
        ReferenceEquals(one.Bound, other.Bound) && ReferenceEquals(one.State, other.State) && ReferenceEquals(one.Sources, other.Sources)
        && ReferenceEquals(one.Named, other.Named) && ReferenceEquals(one.Output, other.Output);
}
