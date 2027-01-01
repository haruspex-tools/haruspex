using System.Globalization;
using System.Text;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;

namespace Haruspex.Cli.Output;

/// <summary>What <c>haruspex graph</c> says without <c>--json</c>: how much there is, and what can't be told, by how far each doubt goes and why.</summary>
internal static class GraphSummary
{
    /// <summary>The scopes, the widest first, each with what it says of the uses that have it.</summary>
    private static readonly (GraphScope Scope, string Says)[] Scopes =
    [
        (GraphScope.Any, "may reach any object"),
        (GraphScope.Names, "may reach only an object of a name it gives"),
        (GraphScope.Outside, "lead outside the database"),
    ];

    /// <summary>The text for <paramref name="graph"/>, each line ended.</summary>
    public static string Of(DependencyGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var scripts = graph.Nodes.Count(n => n.Kind == "script");
        var queries = graph.Nodes.Count(n => n.Kind == "query-file");

        // The server's own objects and another database's are nodes only because something here uses them.
        var objects = graph.Nodes.Count(n => n.Origin is "source" or "reference" or "statement" && n.Kind is not ("script" or "query-file"));
        var text = new StringBuilder();
        Line(text, $"haruspex: {Counted(objects, "object")}, {Counted(scripts, "script")}, {Counted(queries, "query file")} and {Counted(graph.Edges.Count, "edge")}.");
        Line(text, $"{Counted(graph.Unresolved.Count, "use")} can't be told{(graph.Unresolved.Count == 0 ? "." : " (--json lists each):")}");
        if (graph.Unresolved.Count > 0)
        {
            foreach (var (scope, says) in Scopes)
            {
                var uses = graph.Unresolved.Where(u => u.Scope == scope).ToList();
                Line(text, $"  {uses.Count} {says}");
                var reasons = uses.GroupBy(Plain).Select(g => (Why: g.Key, Count: g.Count())).OrderByDescending(r => r.Count).ThenBy(r => r.Why, StringComparer.Ordinal).ToList();
                var width = reasons.Count == 0 ? 0 : reasons[0].Count.ToString(CultureInfo.InvariantCulture).Length;
                foreach (var (why, count) in reasons)
                    Line(text, $"    {count.ToString(CultureInfo.InvariantCulture).PadLeft(width)}  {why}");
            }
        }

        Line(text, $"{Counted(graph.Unread.Count, "part")} of the source {(graph.Unread.Count == 1 ? "wasn't" : "weren't")} read{(graph.Unread.Count == 0 ? "." : " (--json lists each).")}");
        return text.ToString();
    }

    /// <summary>A reason in words that are true of every use that has it; one that isn't known here is given as it is.</summary>
    internal static string Plain(GraphUnresolved use) => use.Reason switch
    {
        UnresolvedReasons.MissingObject => use.IsCall ? "a procedure or a function that nothing in the project surely has" : "a name that nothing in the project surely has",
        UnresolvedReasons.KindNotHeld => "a name that nothing in the project surely has, which may be of a kind the graph doesn't have",
        UnresolvedReasons.NameMayChange => "a name that may come to mean another object",
        UnresolvedReasons.WholeSchema => "whatever else a schema has",
        UnresolvedReasons.MaybeThisDatabase => "a name in a database that may be this one",
        UnresolvedReasons.OtherDatabase => "a name in another database or on another server",
        UnresolvedReasons.CallerTable => "a temporary table that may be the caller's",
        UnresolvedReasons.CallerProcedure => "a temporary procedure that the caller makes",
        UnresolvedReasons.CallerCursor => "a cursor that may be the caller's",
        UnresolvedReasons.HistoryNotNamed => "a history table that the server names",
        UnresolvedReasons.DdlEvent => "a statement whose event isn't known, which may fire a trigger on the database or the server",
        UnresolvedReasons.SynonymOfSynonym => "a synonym for another synonym",
        UnresolvedReasons.Encrypted => "a module whose text is encrypted",
        UnresolvedReasons.ClrBody => "code in an assembly",
        UnresolvedReasons.NoBody => "a module whose text the source doesn't have",
        UnresolvedReasons.DefinedTwice => "an object that more than one statement defines, changes or drops",
        UnresolvedReasons.ProcedureNumber => "a later number of a numbered procedure",
        UnresolvedReasons.StatementNotHandled => "a statement or a table source that haruspex doesn't read",
        UnresolvedReasons.NameNotHandled => "a name that haruspex doesn't read",
        UnresolvedReasons.DynamicSql => "SQL in a string that can't be read in full",
        UnresolvedReasons.ProcedureVariable => "a procedure whose name is in a variable",
        UnresolvedReasons.SystemProcedure => "a procedure that may be the server's own",
        UnresolvedReasons.FunctionTakesName => "a function that is given a name or SQL in a string",
        UnresolvedReasons.TypeMethod => "a method or a property of a value",
        UnresolvedReasons.RunsElsewhere => "code that another database or server runs",
        UnresolvedReasons.ReadsElsewhere => "rows from outside the database",
        UnresolvedReasons.ServiceBroker => "a Service Broker statement, or one whose event a notification is for",
        UnresolvedReasons.PartitionFunction => "a change to a partition function or scheme",
        var other => other,
    };

    private static string Counted(int count, string what) => TextReport.Counted(count, what);

    private static void Line(StringBuilder text, string line) => text.Append(Visible.Of(line)).Append('\n');
}
