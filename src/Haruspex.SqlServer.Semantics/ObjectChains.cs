using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// How deep a project's objects go in each other. Reading a view reads the views it names, a call reads what it calls, and a write the triggers it may fire, each inside the reading before it, so what the stack must hold is
/// the depth of every body on the way added up. A chain past <see cref="SqlDepth.Most"/> is refused before anything is read (docs/decisions/0274-sql-that-is-too-deep-is-an-error.md).
/// </summary>
/// <remarks>
/// Objects that reach each other count as all of them together, since a reading may go through each once before it comes back to one it is in. The deepest chain is found over those groups, in time that grows with
/// the number of names, and with no call for each level.
/// </remarks>
public static class ObjectChains
{
    /// <summary>What an object costs beside the depth of its text: the calls from one object's reading to the next's.</summary>
    internal const int ForEach = 2;

    /// <summary>The deepest chain of the project's objects when it is too deep, or null.</summary>
    /// <param name="model">The project.</param>
    public static ObjectChain? Find(DatabaseModel model) => Find(model, SqlDepth.Most);

    /// <summary>The same with another limit, which a test gives.</summary>
    internal static ObjectChain? Find(DatabaseModel model, int most)
    {
        ArgumentNullException.ThrowIfNull(model);
        List<SchemaObject> objects = [.. model.Tables, .. model.Views, .. model.Functions, .. model.Procedures, .. model.Triggers, .. model.Synonyms];
        var index = new Dictionary<SchemaObject, int>(ReferenceEqualityComparer.Instance);
        foreach (var one in objects)
            index.TryAdd(one, index.Count);
        var levels = new int[objects.Count];
        var uses = new int[objects.Count][];
        for (var i = 0; i < objects.Count; i++)
        {
            var names = new Names(objects[i].Name.Schema, anyDatabase: false, model.CompatibilityLevel);
            levels[i] = ForEach;
            foreach (var text in Texts(objects[i]))
            {
                text.Accept(names);
                if (text.ScriptTokenStream is { } tokens && text.FirstTokenIndex >= 0)
                    levels[i] = Math.Max(levels[i], ForEach + SqlDepth.Of(tokens, text.FirstTokenIndex, text.LastTokenIndex).Levels);
            }

            uses[i] = [.. names.Found.SelectMany(n => Named(model, n)).Concat(Beside(model, objects[i])).Where(index.ContainsKey).Select(o => index[o]).Distinct()];
        }

        return Deepest(uses, levels) is var (chain, sum) && sum > most ? new ObjectChain([.. chain.Select(i => objects[i])], sum) : null;
    }

    /// <summary>
    /// The objects a reading of which may come back to an object being read: those on a cycle of reads, and those that reach one. A name of another database counts as this one's, and a scalar function that calls itself
    /// counts too, so there may be more than SQL Server would refuse.
    /// </summary>
    /// <remarks>What uses nothing is taken out, then what uses only what was taken out, and so on: what is left reaches a cycle. A trigger isn't counted, since a read fires none.</remarks>
    public static IReadOnlySet<SchemaObject> ReachingACycle(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var left = new Dictionary<SchemaObject, int>(ReferenceEqualityComparer.Instance);
        var users = new Dictionary<SchemaObject, List<SchemaObject>>(ReferenceEqualityComparer.Instance);
        foreach (var one in (SchemaObject[])[.. model.Tables, .. model.Views, .. model.Functions, .. model.Procedures, .. model.Synonyms])
        {
            var names = new Names(one.Name.Schema, anyDatabase: true, model.CompatibilityLevel);
            foreach (var text in Texts(one))
                text.Accept(names);
            var uses = names.Found.SelectMany(n => Named(model, n)).Concat(one is Synonym { For: { Server: null } target } ? Named(model, new ObjectName(target.Schema ?? "dbo", target.Name)) : []).ToHashSet(ReferenceEqualityComparer.Instance);
            left[one] = uses.Count;
            foreach (var used in uses.Cast<SchemaObject>())
            {
                if (!users.TryGetValue(used, out var its))
                    users[used] = its = [];
                its.Add(one);
            }
        }

        var settled = new Stack<SchemaObject>(left.Where(o => o.Value == 0).Select(o => o.Key));
        while (settled.TryPop(out var one))
        {
            left.Remove(one);
            foreach (var user in users.GetValueOrDefault(one) ?? [])
            {
                if (--left[user] == 0)
                    settled.Push(user);
            }
        }

        return left.Keys.ToHashSet<SchemaObject>(ReferenceEqualityComparer.Instance);
    }

    private static IEnumerable<TSqlFragment> Texts(SchemaObject one) => one switch
    {
        View { Query: { } query } => [query],
        InlineFunction { Query: { } query } => [query],
        TableFunction { Body: SqlBody { Statements: var table } } => [table],
        ScalarFunction { Body: SqlBody { Statements: var scalar } } => [scalar],
        Procedure { Body: SqlBody { Statements: var procedure } } => [procedure],
        Trigger { Body: SqlBody { Statements: var trigger } } => [trigger],
        Table table => table.Columns.Select(c => c.ComputedExpression).OfType<TSqlFragment>().Concat(table.Checks.Select(c => c.Expression)).Concat(table.Defaults.Select(d => d.Expression)),
        _ => [],
    };

    private static IEnumerable<SchemaObject> Named(DatabaseModel model, ObjectName name) =>
        new[] { model.FindTable(name), model.FindReadable(name), model.FindFunction(name), model.FindProcedure(name) }.OfType<SchemaObject>();

    /// <summary>What an object uses that its text doesn't name: the triggers a write to it may fire, and what a synonym stands for.</summary>
    private static IEnumerable<SchemaObject> Beside(DatabaseModel model, SchemaObject one) => one switch
    {
        Table or View => model.TriggersOn(one.Name),
        Synonym { For: { Server: null, Database: null } target } => Named(model, new ObjectName(target.Schema ?? "dbo", target.Name)),
        _ => [],
    };

    /// <summary>
    /// The heaviest path, a group of objects that reach each other counting as all of them: Tarjan's algorithm, which completes the groups a group uses before it
    /// (docs/internals/07-summaries-and-recursion.md), with a stack of its own in place of calls.
    /// </summary>
    private static (List<int> Chain, int Sum) Deepest(int[][] uses, int[] levels)
    {
        var count = uses.Length;
        var order = new int[count];
        var low = new int[count];
        var group = new int[count];
        Array.Fill(group, -1);
        var visited = 0;
        var waiting = new Stack<int>();
        var walk = new Stack<(int Node, int Next)>();
        List<(List<int> Members, int Sum, int Then)> groups = [];
        for (var start = 0; start < count; start++)
        {
            if (order[start] != 0)
                continue;
            walk.Push((start, 0));
            while (walk.TryPop(out var at))
            {
                var (node, next) = at;
                if (next == 0)
                {
                    order[node] = low[node] = ++visited;
                    waiting.Push(node);
                }
                else if (group[uses[node][next - 1]] < 0)
                {
                    low[node] = Math.Min(low[node], low[uses[node][next - 1]]);
                }

                if (next < uses[node].Length)
                {
                    walk.Push((node, next + 1));
                    if (order[uses[node][next]] == 0)
                        walk.Push((uses[node][next], 0));
                    continue;
                }

                if (low[node] != order[node])
                    continue;
                List<int> members = [];
                int member;
                do
                {
                    member = waiting.Pop();
                    group[member] = groups.Count;
                    members.Add(member);
                }
                while (member != node);
                members.Reverse();
                var then = members.SelectMany(m => uses[m]).Select(u => group[u]).Where(g => g != groups.Count).DefaultIfEmpty(-1).MaxBy(g => g < 0 ? 0 : groups[g].Sum);
                groups.Add((members, members.Sum(m => levels[m]) + (then < 0 ? 0 : groups[then].Sum), then));
            }
        }

        if (groups.Count == 0)
            return ([], 0);
        List<int> chain = [];
        var top = groups.MaxBy(g => g.Sum);
        for (var one = top; ; one = groups[one.Then])
        {
            chain.AddRange(one.Members);
            if (one.Then < 0)
                return (chain, top.Sum);
        }
    }

    /// <summary>The names a text gives of tables, views, functions and procedures, each as every object of the database it may mean.</summary>
    private sealed class Names(string own, bool anyDatabase, int? level) : TSqlFragmentVisitor
    {
        public HashSet<ObjectName> Found { get; } = [];

        public override void Visit(SchemaObjectName node)
        {
            if (node.ServerIdentifier is not null || (node.DatabaseIdentifier is not null && !anyDatabase) || node.BaseIdentifier is not { Value: var name })
                return;
            if (node.SchemaIdentifier is { Value: { Length: > 0 } given })
            {
                Found.Add(new ObjectName(given, name));
                return;
            }

            Bare(name);
        }

        // A built-in rowset function's name is an ordinary one below the level that has it, and this is asked before any call is settled (OwnRowsetFunctions).
        public override void Visit(TableReference node)
        {
            if (OwnRowsetFunctions.Called(node) is { } function && !(level >= RowsetFunctions.LevelOf(function)))
                Bare(OwnRowsetFunctions.Written(node));
        }

        private void Bare(string name)
        {
            Found.Add(new ObjectName(own, name));
            Found.Add(new ObjectName("dbo", name));
        }

        public override void Visit(FunctionCall call)
        {
            if (call.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [.., var schema] })
                Found.Add(new ObjectName(schema.Value, call.FunctionName.Value));
        }
    }
}
