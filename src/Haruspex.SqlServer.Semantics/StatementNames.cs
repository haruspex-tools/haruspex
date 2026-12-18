using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The names a statement writes that decide when SQL Server refuses a column it can't find (the warning HAR2110): the tables and
/// functions it names, in the order the server binds them, the temporary tables a body creates, and an <c>ORDER BY</c> name the
/// select list gives. Names are read here, in Semantics, and inference reads only what they mean.
/// </summary>
public static class StatementNames
{
    /// <summary>
    /// The tables and functions a fragment names, in the order SQL Server binds them (observed in
    /// <c>BindingObservationTests.ColumnsNotFound</c>): a CTE's before the statement's, and in a query FROM, then WHERE, GROUP BY
    /// and HAVING, then the select list. A CTE's name is left out, and so is an INSERT's target, which the server binds after the
    /// rows it inserts. A name without a schema is looked for in <paramref name="schema"/> and then in <c>dbo</c>.
    /// </summary>
    /// <param name="fragment">The statement, or a view's or function's query.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="schema">The module's schema; null for a query file, whose callers' default schema isn't known.</param>
    public static IReadOnlyList<WrittenObject> InBindingOrder(TSqlFragment fragment, DatabaseModel model, string? schema)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        var finder = new NameFinder();
        fragment.Accept(finder);
        return [.. finder.Ordered
            .Where(n => !(n.Name.ServerIdentifier is null && n.Name.DatabaseIdentifier is null && n.Name.SchemaIdentifier is null && finder.Ctes.Contains(n.Name.BaseIdentifier.Value)))
            .Select(n => Meaning(n.Name, n.Function, model, schema))];
    }

    private static WrittenObject Meaning(SchemaObjectName name, bool function, DatabaseModel model, string? schema)
    {
        var written = string.Join('.', name.Identifiers.Select(i => i.Value));
        if (name.BaseIdentifier.Value.StartsWith('#'))
            return new WrittenObject(written, WrittenObjectKind.Temporary, null);
        if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
            return new WrittenObject(written, WrittenObjectKind.Elsewhere, null);
        var candidates = name.SchemaIdentifier is { Value: var given } ? [given] : new[] { schema, "dbo" }.OfType<string>();
        var found = candidates
            .Select(c => new ObjectName(c, name.BaseIdentifier.Value))
            .Select(c => (SchemaObject?)model.FindTable(c) ?? model.FindReadable(c))
            .FirstOrDefault(o => o is not null);
        return found is null || (function && found is not Function)
            ? new WrittenObject(written, WrittenObjectKind.Missing, null)
            : new WrittenObject(written, WrittenObjectKind.Found, found);
    }

    /// <summary>The statements of a fragment, at any depth, that create <paramref name="temporary"/>: CREATE TABLE or SELECT … INTO.</summary>
    /// <param name="fragment">A body's statements.</param>
    /// <param name="temporary">The temporary table's name, as a source gives it, with its <c>#</c>.</param>
    public static IReadOnlyList<TSqlStatement> Creating(TSqlFragment fragment, string temporary)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new CreateFinder(temporary);
        fragment.Accept(finder);
        return finder.Made;
    }

    /// <summary>Whether a statement surely creates <paramref name="temporary"/> when it runs: CREATE TABLE, SELECT … INTO, or a block whose own statements do.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="temporary">The temporary table's name.</param>
    public static bool Creates(TSqlStatement statement, string temporary) => statement switch
    {
        CreateTableStatement create => Is(create.SchemaObjectName, temporary),
        SelectStatement { Into: { } into } => Is(into, temporary),
        BeginEndBlockStatement block => block.StatementList.Statements.Any(s => Creates(s, temporary)),
        _ => false,
    };

    private static bool Is(SchemaObjectName name, string temporary) => NameComparison.Folded.Equals(name.BaseIdentifier.Value, temporary);

    /// <summary>The column a reference names, its last part as written.</summary>
    /// <param name="reference">The reference.</param>
    public static string Column(ColumnReferenceExpression reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.MultiPartIdentifier.Identifiers[^1].Value;
    }

    /// <summary>
    /// Whether an <c>ORDER BY</c> expression of a query is a column of its select list rather than of a source: a one-part name
    /// the select list gives a column, or any one-part name where the select list has a star (SQL Server's rule).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="expression">The ORDER BY expression.</param>
    public static bool NamesSelectListColumn(QuerySpecification query, ScalarExpression expression)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (expression is not ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [var one] })
            return false;
        return query.SelectElements.Any(e => e is SelectStarExpression)
            || query.SelectElements.Select(Listed).OfType<string>().Any(n => NameComparison.Folded.Equals(n, one.Value));
    }

    private static string? Listed(SelectElement element) => element switch
    {
        SelectScalarExpression { ColumnName.Value: { } alias } => alias,
        SelectScalarExpression { ColumnName: { } named } => named.Identifier?.Value,
        SelectScalarExpression { Expression: ColumnReferenceExpression { MultiPartIdentifier.Identifiers: [.., var last] } } => last.Value,
        _ => null,
    };

    private sealed class NameFinder : TSqlFragmentVisitor
    {
        private readonly HashSet<TableReference> targets = new(ReferenceEqualityComparer.Instance);
        private readonly List<(SchemaObjectName Name, bool Function, bool InCte)> names = [];
        private int ctes;

        public HashSet<string> Ctes { get; } = new(NameComparison.Folded);

        /// <summary>The names, those in a CTE first.</summary>
        public IEnumerable<(SchemaObjectName Name, bool Function)> Ordered => names.OrderBy(n => n.InCte ? 0 : 1).Select(n => (n.Name, n.Function));

        public override void ExplicitVisit(CommonTableExpression node)
        {
            Ctes.Add(node.ExpressionName.Value);
            ctes++;
            base.ExplicitVisit(node);
            ctes--;
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            node.FromClause?.Accept(this);
            node.WhereClause?.Accept(this);
            node.GroupByClause?.Accept(this);
            node.HavingClause?.Accept(this);
            foreach (var element in node.SelectElements)
                element.Accept(this);
            node.TopRowFilter?.Accept(this);
            node.OrderByClause?.Accept(this);
            node.OffsetClause?.Accept(this);
        }

        public override void Visit(InsertSpecification node)
        {
            if (node.Target is { } target)
                targets.Add(target);
        }

        public override void Visit(NamedTableReference node)
        {
            if (!targets.Contains(node))
                names.Add((node.SchemaObject, false, ctes > 0));
        }

        public override void Visit(SchemaObjectFunctionTableReference node) => names.Add((node.SchemaObject, true, ctes > 0));
    }

    private sealed class CreateFinder(string temporary) : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Made { get; } = [];

        public override void Visit(CreateTableStatement node)
        {
            if (Is(node.SchemaObjectName, temporary))
                Made.Add(node);
        }

        public override void Visit(SelectStatement node)
        {
            if (node.Into is { } into && Is(into, temporary))
                Made.Add(node);
        }
    }
}
