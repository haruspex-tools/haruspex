using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The graph of a SQL Server project's objects: every table, view, procedure, function, trigger, synonym, sequence, type, XML schema collection, assembly, aggregate, queue, rule,
/// default and security policy, and what the body of each module reads, writes, runs and names. What a body does that can't be told is said, with its reason and how far the doubt goes.
/// </summary>
/// <remarks>
/// A name inside a string isn't in it yet, nor what a deployment script or a query file does. How far each doubt goes is in
/// docs/decisions/0280-the-graph-says-how-far-each-doubt-goes.md.
/// </remarks>
public static class ObjectGraph
{
    /// <summary>The value of <see cref="DependencyGraph.Engine"/> that says the kinds and reasons are this layer's.</summary>
    public const string Engine = "sql-server";

    /// <summary>The graph of <paramref name="model"/>.</summary>
    /// <param name="model">The project's model, read with its statements (<see cref="DatabaseModel.Kept"/>).</param>
    /// <exception cref="ArgumentException">The model was read without them, so that the graph would lack what only they say.</exception>
    public static DependencyGraph Of(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        OwnRowsetFunctions.Settle(model);
        return new GraphBuilder(model, OtherModules.OnServer(model, model)).Build();
    }
}
