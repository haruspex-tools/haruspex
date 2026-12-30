using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The graph of a SQL Server project's objects: every table, view, procedure, function, trigger, synonym, sequence, type, XML schema collection, assembly, aggregate, queue, rule,
/// default and security policy, and what the body of each module reads, writes, runs and names. What a body does that can't be told is said, with its reason and how far the doubt goes.
/// </summary>
/// <remarks>
/// It holds only what is written in a body, and the table a trigger is on. What nobody writes there isn't in it yet: that a write fires a trigger, a foreign key, a computed
/// column's or a constraint's expression, what a synonym stands for, and the types of columns and parameters
/// (docs/decisions/0280-the-graph-says-how-far-each-doubt-goes.md).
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
        return new GraphBuilder(model).Build();
    }
}
