using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A body's labels, each with the statement list it stands in, and each <c>GOTO</c> with the statement lists around it: what
/// <see cref="Walker"/> needs to know whether it follows a jump, read once before the walk.
/// </summary>
internal sealed class BodyLabels : TSqlFragmentVisitor
{
    /// <summary>A body with no label and no GOTO.</summary>
    public static BodyLabels None { get; } = new();

    private readonly Stack<StatementList> around = new();

    private readonly List<(LabelStatement Label, StatementList? In)> labels = [];

    private readonly Dictionary<GoToStatement, StatementList[]> jumps = new(ReferenceEqualityComparer.Instance);

    private BodyLabels()
    {
    }

    /// <summary>The labels and GOTOs of a body.</summary>
    public static BodyLabels Of(StatementList body)
    {
        var read = new BodyLabels();
        body.Accept(read);
        return read;
    }

    /// <summary>
    /// The one label <paramref name="jump"/> may name; null when several may be it, or none. The server's collation decides, which
    /// nothing says (observed: A_goto_jumps_forward_or_back_out_of_blocks_and_into_them_but_not_into_try).
    /// </summary>
    public LabelStatement? Of(GoToStatement jump) => Named(jump) is [var (label, _)] ? label : null;

    /// <summary>
    /// Whether a <c>GOTO</c> may jump back, so that statements read once may run again from a state no walk reads. It is asked of the text, since a walk may stop
    /// before it reaches the jump.
    /// </summary>
    public bool MayRepeat => jumps.Keys.Any(jump => Named(jump).Any(l => l.Label.StartOffset < jump.StartOffset));

    private List<(LabelStatement Label, StatementList? In)> Named(GoToStatement jump) =>
        [.. labels.Where(l => NameComparison.Server.May(l.Label.Value.TrimEnd(':'), jump.LabelName.Value))];

    public override void ExplicitVisit(StatementList node)
    {
        around.Push(node);
        base.ExplicitVisit(node);
        around.Pop();
    }

    public override void Visit(LabelStatement node) =>
        labels.Add((node, around.TryPeek(out var list) && list.Statements.Contains(node) ? list : null));

    public override void Visit(GoToStatement node) => jumps[node] = [.. around];

    /// <summary>
    /// Why the walk can't follow <paramref name="jump"/>, or null when it can: to the one label of its name, later in the
    /// body, in a statement list the GOTO is in or one around it.
    /// </summary>
    public string? Unfollowed(GoToStatement jump)
    {
        var name = jump.LabelName.Value;
        var named = Named(jump);
        if (named is not [var (label, list)])
            return named.Count == 0 ? $"GOTO {name} names no label of the body" : $"GOTO {name} may name {named.Count} labels of the body";
        if (label.StartOffset < jump.StartOffset)
            return $"GOTO {name} jumps back, making a loop, which is not followed";
        if (list is null || !jumps[jump].Contains(list))
            return $"GOTO {name} jumps into a block it is not in, which is not followed";
        return null;
    }
}
