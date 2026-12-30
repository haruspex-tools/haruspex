using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A visitor that knows what is in scope where it stands: the CTEs whose names hide an object's, and the sources of each enclosing FROM clause, by which
/// a call on a column (<c>o.doc.value(…)</c>) is told from a function's (<c>dbo.price(…)</c>). A reader of names derives from it.
/// </summary>
internal abstract class ScopedFinder(DatabaseModel model, SchemaSearch search, Dictionary<string, TableDefinition> variables) : TSqlFragmentVisitor
{
    private readonly HashSet<WithCtesAndXmlNamespaces> read = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TableReference> applied = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<List<TableReference>> scopes = new();
    private List<string> ctes = [];

    /// <summary>The aliases of targets of <c>MERGE</c>, which ScriptDom keeps with the statement and not with the target.</summary>
    protected Dictionary<TableReference, string> TargetAliases { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The project's model.</summary>
    protected DatabaseModel Model { get; } = model;

    /// <summary>Where a name without a schema is looked for.</summary>
    protected SchemaSearch Search { get; } = search;

    /// <summary>The names of the CTEs in scope.</summary>
    protected IReadOnlyList<string> Ctes => ctes;

    /// <summary>The sources in scope, those of the nearest FROM clause first.</summary>
    protected IEnumerable<IReadOnlyList<TableReference>> InScope => scopes;

    /// <summary>The tables that <paramref name="fragment"/> declares as variables, by name.</summary>
    /// <param name="fragment">The fragment.</param>
    public static Dictionary<string, TableDefinition> TableVariables(TSqlFragment fragment)
    {
        var finder = new VariableFinder();
        fragment.Accept(finder);
        return finder.Tables;
    }

    /// <summary>Called before a statement's CTEs are read, which come before the statement itself.</summary>
    /// <param name="statement">The statement.</param>
    protected virtual void Entering(StatementWithCtesAndXmlNamespaces statement)
    {
    }

    // A CTE's name is in scope in its own query, in those after it and in the statement, and nowhere else.
    public override void ExplicitVisit(SelectStatement node) => Statement(node, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(InsertStatement node) => Statement(node, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(UpdateStatement node) => Statement(node, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(DeleteStatement node) => Statement(node, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(MergeStatement node) => Statement(node, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(WithCtesAndXmlNamespaces node)
    {
        if (!read.Add(node))
            return;
        foreach (var cte in node.CommonTableExpressions)
        {
            ctes.Add(cte.ExpressionName.Value);
            cte.QueryExpression.Accept(this);
        }
    }

    public override void ExplicitVisit(QuerySpecification node) => Scope(node.FromClause, () => base.ExplicitVisit(node));

    public override void ExplicitVisit(UpdateSpecification node) => Scope(Seen(node, node.FromClause), () => base.ExplicitVisit(node));

    public override void ExplicitVisit(DeleteSpecification node) => Scope(Seen(node, node.FromClause), () => base.ExplicitVisit(node));

    // A derived table sees its FROM clause's other sources only where it is applied to them.
    public override void ExplicitVisit(UnqualifiedJoin node)
    {
        if (node.UnqualifiedJoinType is UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply)
            applied.UnionWith(Sources(node.SecondTableReference));
        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(QueryDerivedTable node)
    {
        if (applied.Contains(node) || !scopes.TryPop(out var beside))
        {
            base.ExplicitVisit(node);
            return;
        }

        base.ExplicitVisit(node);
        scopes.Push(beside);
    }

    private void Statement(StatementWithCtesAndXmlNamespaces node, Action visit)
    {
        var outer = ctes;
        ctes = [.. outer];
        Entering(node);
        node.WithCtesAndXmlNamespaces?.Accept(this);
        visit();
        ctes = outer;
    }

    /// <summary>The sources whose columns an <c>UPDATE</c> or a <c>DELETE</c> sees: those of its FROM clause.</summary>
    /// <param name="write">The write.</param>
    /// <param name="from">Its FROM clause, if it has one.</param>
    protected virtual IEnumerable<TableReference> Seen(DataModificationSpecification write, FromClause? from) => from?.TableReferences ?? [];

    private void Scope(FromClause? from, Action visit) => Scope(from?.TableReferences ?? [], visit);

    /// <summary>Visits what sees the columns of <paramref name="references"/>.</summary>
    /// <param name="references">The sources, their joins closed.</param>
    /// <param name="visit">What visits it.</param>
    protected void Scope(IEnumerable<TableReference> references, Action visit)
    {
        scopes.Push([.. references.SelectMany(Sources)]);
        visit();
        scopes.Pop();
    }

    /// <summary>The sources of a FROM clause's reference, its joins opened.</summary>
    protected static IEnumerable<TableReference> Sources(TableReference reference) => reference switch
    {
        JoinTableReference join => Sources(join.FirstTableReference).Concat(Sources(join.SecondTableReference)),
        JoinParenthesisTableReference parenthesis => Sources(parenthesis.Join),
        OdbcQualifiedJoinTableReference odbc => Sources(odbc.TableReference),
        _ => [reference],
    };

    /// <summary>Whether a call in FROM is XML's <c>nodes()</c> of a column in scope.</summary>
    protected bool IsNodes(SchemaObjectFunctionTableReference call) =>
        call.Columns.Count > 0 && XmlMethods.Named(call.SchemaObject.BaseIdentifier.Value) == XmlMethod.Nodes
        && IsMethodsColumn([.. call.SchemaObject.Identifiers.SkipLast(1).Select(i => i.Value)], type => type == TypeMethods.Xml);

    /// <summary>
    /// Whether the parts before a call's name are surely a column whose type has the method, so that the call is the method's: <c>doc</c>, <c>o.doc</c> or
    /// <c>dbo.orders.doc</c>. SQL Server takes the name for a function's schema where the column's type hasn't (observed:
    /// <c>A_column_whose_type_has_no_methods_does_not_hide_a_function</c>), so a column whose type isn't known doesn't count.
    /// </summary>
    /// <param name="parts">The parts before the call's name.</param>
    /// <param name="has">Whether the type, as <see cref="TypeMethods.Of"/> gives it, has the method.</param>
    protected bool IsMethodsColumn(IReadOnlyList<string> parts, Func<string?, bool> has)
    {
        foreach (var sources in scopes)
        {
            var named = sources.Select(s => (Source: s, Match: parts.Count == 1 ? NameMatch.Same : Exposes(s, [.. parts.SkipLast(1)]))).Where(s => s.Match != NameMatch.Different).ToList();
            if (named.Count == 0)
                continue;

            // The nearest scope that has the column decides; one that may have it leaves the rest unread.
            var having = named.Select(s => s.Match == NameMatch.Same ? HasColumn(s.Source, parts[^1], has) : null).ToList();
            if (having.Any(h => h is true))
                return true;
            if (having.Any(h => h is null) || parts.Count > 1)
                return false;
        }

        return false;
    }

    private NameMatch Exposes(TableReference source, IReadOnlyList<string> qualifier) => (source, qualifier) switch
    {
        _ when TargetAliases.TryGetValue(source, out var given) => qualifier is [var one] ? Model.Names.Compare(given, one) : NameMatch.Different,
        (TableReferenceWithAlias { Alias.Value: var alias }, [var only]) => Model.Names.Compare(alias, only),
        (NamedTableReference { Alias: null, SchemaObject.BaseIdentifier.Value: var name }, [var only]) => Model.Names.Compare(name, only),
        (NamedTableReference { Alias: null, SchemaObject: { SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var name } }, [var first, var second]) =>
            (Model.Names.Compare(schema, first), Model.Names.Compare(name, second)) switch
            {
                (NameMatch.Same, NameMatch.Same) => NameMatch.Same,
                (NameMatch.Different, _) or (_, NameMatch.Different) => NameMatch.Different,
                _ => NameMatch.Unsure,
            },
        _ => NameMatch.Different,
    };

    /// <summary>Whether a source surely has a column of this name whose type has the method; false where it surely has none of the name, null where neither is known.</summary>
    private bool? HasColumn(TableReference source, string column, Func<string?, bool> has) => source switch
    {
        // The one column of nodes() is xml.
        VariableMethodCallTableReference { Columns: var columns } => Among(columns, c => c.Value, _ => has(TypeMethods.Xml), column, Model.Names),
        SchemaObjectFunctionTableReference { Columns: { Count: > 0 } columns } call when XmlMethods.Named(call.SchemaObject.BaseIdentifier.Value) == XmlMethod.Nodes =>
            Among(columns, c => c.Value, _ => has(TypeMethods.Xml), column, Model.Names),
        NamedTableReference named when Table(named.SchemaObject) is { } table => Among(table.Columns, c => c.Name, c => has(TypeMethods.Of(c.Type)), column, Model.Names),

        // The server's collation compares a table variable's columns, which no source records.
        VariableTableReference { Variable.Name: var name } when variables.GetValueOrDefault(name) is { } declared =>
            Among(declared.ColumnDefinitions, c => c.ColumnIdentifier.Value, c => has(c.DataType is XmlDataTypeReference ? TypeMethods.Xml : null), column, NameComparison.Server),
        _ => null,
    };

    private static bool? Among<T>(IEnumerable<T> columns, Func<T, string> name, Func<T, bool> has, string written, NameComparison names)
    {
        var may = columns.Select(c => (Column: c, Match: names.Compare(name(c), written))).Where(c => c.Match != NameMatch.Different).ToList();
        return may switch
        {
            [] => false,
            [(var only, NameMatch.Same)] when has(only) => true,
            _ => null,
        };
    }

    private Table? Table(SchemaObjectName name) =>
        name.DatabaseIdentifier is not null || name.ServerIdentifier is not null || Model.ServerNames.Taking(name.SchemaIdentifier?.Value, name.BaseIdentifier.Value) is not null ? null
        : name.SchemaIdentifier is { Value: var schema } ? Model.FindTable(new ObjectName(schema, name.BaseIdentifier.Value))
        : ctes.Any(c => Model.Names.Compare(c, name.BaseIdentifier.Value) != NameMatch.Different) ? null
        : DefinitionReads.Found(Model, name.BaseIdentifier.Value, Search) as Table;

    /// <summary>The tables a body declares as variables, by name.</summary>
    private sealed class VariableFinder : TSqlFragmentVisitor
    {
        // Two that differ only in case are refused (HAR1022).
        public Dictionary<string, TableDefinition> Tables { get; } = new(NameComparison.Folded);

        public override void Visit(DeclareTableVariableBody node)
        {
            if (node.VariableName is { Value: var name })
                Tables[name] = node.Definition;
        }
    }
}
