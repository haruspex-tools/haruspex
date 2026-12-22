namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Makes a failing case smaller while it still fails (delta debugging, in the greedy form test-case reducers such as C-Reduce
/// use): first the procedure's body, then the data, then the schema. Each move makes the text strictly shorter, so the search ends; a move is
/// kept only when the case still breaks the same claim, which the caller's test decides by running it on the server.
/// </summary>
internal static class Shrinker
{
    /// <summary>The smallest body and data found within <paramref name="budget"/> tries, and before <paramref name="outOfTime"/> says so, with the number of tries made.</summary>
    public static async Task<(Node Body, DataSet Data, int Tries)> ShrinkAsync(Node body, DataSet data, Func<Node, DataSet, Task<bool>> fails, int budget, Func<bool>? outOfTime = null)
    {
        // Asked before each try: one finding's candidates, each deployed and run, once took a batch seventeen minutes.
        var tries = 0;
        bool Over() => tries >= budget || outOfTime?.Invoke() == true;
        var progress = true;
        while (progress && !Over())
        {
            progress = false;
            foreach (var candidate in Smaller(body))
            {
                if (Over())
                    break;
                tries++;
                if (await fails(candidate, data).ConfigureAwait(false))
                {
                    body = candidate;
                    progress = true;
                    break;
                }
            }
        }

        // The data: whole tables first, then each row, children before the parents they refer to.
        foreach (var table in data.Schema.Tables.Reverse())
        {
            if (Over())
                break;
            var without = data with { Rows = [.. data.Rows.Where(r => r.Table != table)] };
            if (without.Rows.Count < data.Rows.Count)
            {
                tries++;
                if (await fails(body, without).ConfigureAwait(false))
                    data = without;
            }
        }

        foreach (var row in data.Rows.Reverse().ToList())
        {
            if (Over())
                break;
            tries++;
            var without = data.Without(row);
            if (await fails(body, without).ConfigureAwait(false))
                data = without;
        }

        // The schema last, when nothing left needs most of it.
        progress = true;
        while (progress && !Over())
        {
            progress = false;
            foreach (var candidate in DatabaseSchema.Smaller(data, body.ToString()))
            {
                if (Over())
                    break;
                tries++;
                if (await fails(body, candidate).ConfigureAwait(false))
                {
                    data = candidate;
                    progress = true;
                    break;
                }
            }
        }

        return (body, data, tries);
    }

    /// <summary>Every tree one move smaller than <paramref name="node"/>, the biggest moves first: those nearest the root.</summary>
    public static IEnumerable<Node> Smaller(Node node)
    {
        var length = node.ToString().Length;
        foreach (var candidate in Own(node))
        {
            if (candidate.ToString().Length < length)
                yield return candidate;
        }

        for (var i = 0; i < node.Kids.Length; i++)
        {
            foreach (var kid in Smaller(node.Kids[i]))
                yield return node.With(i, kid);
        }
    }

    /// <summary>The moves that replace <paramref name="node"/> itself.</summary>
    private static IEnumerable<Node> Own(Node node)
    {
        switch (node.Role)
        {
            case Role.List when node.Kids.Length > 1:
                for (var i = 0; i < node.Kids.Length; i++)
                    yield return node with { Kids = node.Kids.RemoveAt(i) };
                break;
            case Role.Optional when !node.IsEmpty:
                yield return Node.Empty;
                break;
            case Role.Expression:
                foreach (var d in Inside(node, n => n.Role == Role.Expression && n.Family == node.Family))
                    yield return d;
                yield return Node.Expr(node.Family!.Value, $"CAST(NULL AS {node.Family.Value.NullType()})");
                yield return Node.Expr(node.Family.Value, Literals.For(node.Family.Value)[0]);
                break;
            case Role.Predicate:
                foreach (var d in Inside(node, n => n.Role == Role.Predicate))
                    yield return d;
                yield return Node.Condition("1 = 1");
                break;
            case Role.Source:
                foreach (var d in Inside(node, n => n.Role == Role.Source))
                    yield return d;
                break;
            case Role.Query:
                foreach (var d in Inside(node, n => n.Role == Role.Query))
                    yield return d;
                break;
            case Role.Statement:
                // A branch in place of its IF.
                foreach (var d in Inside(node, n => n.Role == Role.Statement))
                    yield return d;
                break;
            default:
                break;
        }
    }

    /// <summary>The nodes under <paramref name="node"/> (not itself) that <paramref name="fits"/> accepts, nearest first.</summary>
    private static IEnumerable<Node> Inside(Node node, Func<Node, bool> fits)
    {
        var queue = new Queue<Node>(node.Kids);
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            if (fits(next))
                yield return next;
            foreach (var kid in next.Kids)
                queue.Enqueue(kid);
        }
    }
}
