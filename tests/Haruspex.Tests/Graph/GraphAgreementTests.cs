using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Graph;

/// <summary>
/// Three older readers find some of the names that the graph does, each by its own rules, and claims rest on them; so does a fourth, which follows what a write fires. What any of
/// them finds in a body, the graph has as an edge or a path of edges, over every fixture and every DACPAC checked in.
/// </summary>
public class GraphAgreementTests
{
    public static TheoryData<string> Projects { get; } = [.. GraphSources.All];

    [Theory]
    [MemberData(nameof(Projects))]
    public void What_a_view_or_a_function_names_is_an_edge(string project)
    {
        var (model, graph) = GraphSources.Named(project);
        var bindings = new Bindings(model);
        Assert.Empty(Missing(graph, model.Views.Concat<Module>(model.Functions)
            .SelectMany(m => bindings.For(m.Span, SchemaSearch.Within(m)).ModulesNamed(m).Select(named => (From: m.Name, To: named.Name)))));
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void What_a_definition_reads_is_an_edge(string project)
    {
        var (model, graph) = GraphSources.Named(project);
        Assert.Empty(Missing(graph, Bodies(model).SelectMany(b => DefinitionReads.Of(b.Body, model, b.Module.Name.Schema).Found.Select(found => (From: b.Module.Name, To: found)))));
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void What_an_EXEC_runs_is_an_edge(string project)
    {
        var (model, graph) = GraphSources.Named(project);
        var bindings = new Bindings(model);
        Assert.Empty(Missing(
            graph,
            Bodies(model).SelectMany(b => Calls.In(b.Body).Select(c => bindings.For(b.Module.Span, SchemaSearch.Within(b.Module)).BindCall(c)).OfType<ProcedureCall>().Select(c => (From: b.Module.Name, To: c.Procedure.Name))),
            GraphEdgeKind.Executes));
    }

    /// <summary>
    /// The one trigger that inference is followed to and the graph rightly isn't: a key's cascade counts there as an update and a delete, and this one only deletes from a table
    /// whose trigger is for an insert and an update.
    /// </summary>
    private static readonly (ObjectName Module, string Trigger) OfAnotherEvent = (new ObjectName("depot", "purge"), "depot.stock_audit");

    [Theory]
    [MemberData(nameof(Projects))]
    public void Each_trigger_that_a_statement_is_followed_to_is_reached(string project)
    {
        var (model, graph) = GraphSources.Named(project);
        var reach = new GraphReach(graph);
        Assert.Empty(Fired(model).Where(f => f != OfAnotherEvent)
            .Where(f => !reach.All(GraphReach.Id(f.Module.Schema, f.Module.Name)).Overlaps([GraphReach.Folded($"object:{f.Trigger}"), GraphReach.Folded($"ddl-trigger:{f.Trigger}")]))
            .Select(f => $"{f.Module} -> {f.Trigger}"));
    }

    /// <summary>So that they can't agree by finding nothing.</summary>
    [Fact]
    public void Each_reader_finds_names_to_compare()
    {
        var models = GraphSources.All.Select(p => GraphSources.Named(p).Model).ToList();
        Assert.True(models.Sum(m => m.Views.Concat<Module>(m.Functions).Sum(v => new Bindings(m).For(v.Span, SchemaSearch.Within(v)).ModulesNamed(v).Count)) > 200);
        Assert.True(models.Sum(m => Bodies(m).Sum(b => DefinitionReads.Of(b.Body, m, b.Module.Name.Schema).Found.Count)) > 1000);
        Assert.True(models.Sum(m => Bodies(m).Sum(b => Calls.In(b.Body).Count)) > 100);
        Assert.True(models.Sum(m => Fired(m).Count) > 10);
    }

    /// <summary>The triggers that inference follows each statement of a body to, at any depth.</summary>
    private static List<(ObjectName Module, string Trigger)> Fired(DatabaseModel model)
    {
        var summaries = new Summaries(model, new Dictionary<ObjectName, DeclaredResults>(), [], SessionOptions.NotKnown, [], [], [], [], [], Assumptions.None);
        return
        [
            .. Bodies(model).SelectMany(b => Statements.In(b.Body).SelectMany(s =>
            {
                var at = b.Module.Span.At(s.StartLine, s.StartColumn);
                Fired Write(TableReference target, FromClause? from, DmlEvents events) =>
                    summaries.Triggers.Check(DmlTarget.Of(target, from, (s as StatementWithCtesAndXmlNamespaces)?.WithCtesAndXmlNamespaces, model.Names), summaries.Bindings.For(b.Module.Span, SchemaSearch.Within(b.Module)), events, at);
                var fired = s switch
                {
                    InsertStatement insert => Write(insert.InsertSpecification.Target, null, DmlEvents.Insert),
                    UpdateStatement update => Write(update.UpdateSpecification.Target, update.UpdateSpecification.FromClause, DmlEvents.Update),
                    DeleteStatement delete => Write(delete.DeleteSpecification.Target, delete.DeleteSpecification.FromClause, DmlEvents.Delete),
                    MergeStatement merge => Write(merge.MergeSpecification.Target, null, MergeEvents.Of(merge.MergeSpecification)),
                    _ => summaries.Triggers.Check(s, at),
                };
                return fired.Reached.Select(t => (b.Module.Name, t.Name));
            })).Distinct(),
        ];
    }

    private static List<string> Missing(DependencyGraph graph, IEnumerable<(ObjectName From, ObjectName To)> found, GraphEdgeKind? kind = null)
    {
        var edges = graph.Edges.Where(e => kind is null || e.Kind == kind).Select(e => (e.From, e.To)).ToHashSet();
        return [.. found.Select(f => (From: NodeIds.Of(WantedSet.Objects, f.From.ToString()), To: NodeIds.Of(WantedSet.Objects, f.To.ToString()))).Where(f => !edges.Contains(f)).Select(f => $"{f.From} -> {f.To}").Distinct()];
    }

    private static IEnumerable<(Module Module, TSqlFragment Body)> Bodies(DatabaseModel model) =>
    [
        .. model.Views.Where(v => v.Query is not null).Select(v => ((Module)v, (TSqlFragment)v.Query!)),
        .. model.Functions.OfType<InlineFunction>().Select(f => ((Module)f, (TSqlFragment)f.Query)),
        .. model.Functions.Select(f => (Module: (Module)f, Body: f switch { TableFunction table => table.Body, ScalarFunction scalar => scalar.Body, _ => null }))
            .Concat(model.Procedures.Select(p => (Module: (Module)p, Body: (ModuleBody?)p.Body)))
            .Concat(model.Triggers.Select(t => (Module: (Module)t, Body: (ModuleBody?)t.Body)))
            .Where(m => m.Body is SqlBody).Select(m => (m.Module, (TSqlFragment)((SqlBody)m.Body!).Statements)),
    ];

    private sealed class Calls : TSqlFragmentVisitor
    {
        private readonly List<ExecuteSpecification> found = [];

        public static List<ExecuteSpecification> In(TSqlFragment body)
        {
            var calls = new Calls();
            body.Accept(calls);
            return calls.found;
        }

        public override void Visit(ExecuteSpecification node) => found.Add(node);
    }

    private sealed class Statements : TSqlFragmentVisitor
    {
        private readonly List<TSqlStatement> found = [];

        public static List<TSqlStatement> In(TSqlFragment body)
        {
            var statements = new Statements();
            body.Accept(statements);
            return statements.found;
        }

        public override void Visit(TSqlStatement node) => found.Add(node);
    }
}
