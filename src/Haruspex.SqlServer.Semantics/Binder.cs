using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Binds the names in one body to what they mean: each query's FROM into a scope of sources (tables of the schema, the
/// body's own relations, views and calls, each a <see cref="RelationSymbol"/>), with derived tables, <c>APPLY</c> sides and
/// CTEs bound recursively into a tree (<see cref="BoundQuery"/>); each column reference to the column it reads
/// (<see cref="Resolve(ColumnReferenceExpression, QueryScope)"/>); each <c>EXEC</c> to the procedure it runs. Every reference it cannot bind for certain becomes a
/// <see cref="BindingProblem"/>, never a guess.
/// </summary>
/// <remarks>
/// <para>Binding is a function of a fragment, the scope it is read inside and the names in force, and nothing else: no value,
/// no path. So each query is bound once for each set of names it is read with, the first time it is read, and kept
/// (<see cref="Bindings"/>), as a compiler's semantic model binds a node on demand and keeps it. A statement read on every
/// pass of a loop, or in both arms of a branch, with the same names is bound once.</para>
/// <para>The names in force (<see cref="NameEnvironment"/>) are an argument, not something binding asks for: what a
/// temporary table's columns are at a statement depends on the path to it, which is the walk's to know.</para>
/// </remarks>
public sealed partial class Binder
{
    private readonly Bindings bindings;
    private readonly SourceSpan source;

    /// <summary>Where SQL Server looks for a name the body writes without a schema: in a module's own schema, or the caller's.</summary>
    private readonly SchemaSearch search;

    /// <summary>A binder of one body, keeping what it binds for itself alone.</summary>
    /// <param name="model">The schema the body runs against.</param>
    /// <param name="source">Where the object whose body it is was read; positions in the body are in its file.</param>
    /// <param name="search">Where a name the body writes without a schema is looked for: the module's schema, or a query file's caller's.</param>
    public Binder(DatabaseModel model, SourceSpan source, SchemaSearch search)
        : this(new Bindings(model), source, search)
    {
    }

    internal Binder(Bindings bindings, SourceSpan source, SchemaSearch search)
    {
        this.bindings = bindings;
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.search = search ?? throw new ArgumentNullException(nameof(search));
    }

    private DatabaseModel Model => bindings.Model;

    /// <summary>What a body declares, read once for each body (<see cref="Bindings.Declarations"/>).</summary>
    /// <param name="parameters">The procedure's or function's parameters.</param>
    /// <param name="body">Its statements; null for a body of one expression or query.</param>
    /// <param name="returnTable">A multi-statement function's return table, or null.</param>
    public BodyDeclarations Declarations(IReadOnlyList<Parameter> parameters, StatementList? body = null, DeclaredTable? returnTable = null) =>
        bindings.Declarations(parameters, body, returnTable, source, search);

    // ---- queries ------------------------------------------------------------------------------------------------------

    /// <summary>Binds a query expression read inside <paramref name="outer"/>: a statement's query, a subquery, a CTE's.</summary>
    /// <param name="query">The query.</param>
    /// <param name="outer">The enclosing query's scope, for a subquery; null for an outermost query.</param>
    /// <param name="names">The names in force, for an outermost query; a subquery takes its enclosing scope's.</param>
    public BoundQuery Bind(QueryExpression query, QueryScope? outer, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(names);
        var inForce = outer?.Names ?? names;
        return bindings.Once<BoundQuery>(query, outer, inForce, () => query switch
        {
            QuerySpecification specification => Specification(specification, outer, inForce),
            BinaryQueryExpression operation => new BoundSetOperation(operation, Bind(operation.FirstQueryExpression, outer, inForce), Bind(operation.SecondQueryExpression, outer, inForce)),
            QueryParenthesisExpression parenthesis => new BoundParenthesis(parenthesis, Bind(parenthesis.QueryExpression, outer, inForce)),
            _ => throw new ArgumentException($"{query.GetType().Name} is not a query expression the parser gives.", nameof(query)),
        });
    }

    /// <summary>
    /// Binds a statement's <c>WITH</c>: each CTE in order, so each may read the ones before it, a recursive one (one whose query
    /// reads its own name) with itself in scope. The names it gives are in force for the rest of the statement only.
    /// </summary>
    /// <param name="with">The statement's WITH, or null for none.</param>
    /// <param name="names">The names in force before it.</param>
    public BoundWith BindWith(WithCtesAndXmlNamespaces? with, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (with is null)
            return new BoundWith(names, []);
        // One that names a CTE twice binds with the later in force, but no reader types such a statement (CommonTables.Repeated).
        return bindings.Once(with, null, names, () =>
        {
            var inForce = names;
            var ctes = new List<BoundCommonTable>();
            foreach (var cte in with.CommonTableExpressions)
            {
                var name = cte.ExpressionName.Value;
                var columnList = cte.Columns.Select(c => c.Value).ToList();
                CommonTable symbol;
                BoundQuery query;
                // A name the collation only may take for the CTE's own counts: it is then in scope, and the reference is read as
                // one that may be the CTE (NameEnvironment.MayBeCtes).
                if (DmlTarget.NamesRead(cte.QueryExpression).Any(n => IsOnePart(n) && Model.Names.Compare(n.BaseIdentifier.Value, name) != NameMatch.Different))
                {
                    // Its columns are its anchor's, the first query of its UNION ALL, read before the CTE is in scope.
                    var anchor = Bind(FirstQuery(cte.QueryExpression), null, inForce);
                    symbol = new CommonTable(cte, anchor.Listed(columnList, Model.Names), IsRecursive: true);
                    query = Bind(cte.QueryExpression, null, inForce.WithCte(symbol));
                }
                else
                {
                    query = Bind(cte.QueryExpression, null, inForce);
                    symbol = new CommonTable(cte, query.Listed(columnList, Model.Names), IsRecursive: false);
                }

                ctes.Add(new BoundCommonTable(symbol, query));
                inForce = inForce.WithCte(symbol);
            }

            return new BoundWith(inForce, [.. ctes]);
        });
    }

    /// <summary>A query expression's first query specification, through set operations and parentheses: a recursive CTE's anchor.</summary>
    private static QueryExpression FirstQuery(QueryExpression query) => query switch
    {
        BinaryQueryExpression operation => FirstQuery(operation.FirstQueryExpression),
        _ => query,
    };

    private static bool IsOnePart(SchemaObjectName name) =>
        name is { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null };

    private BoundSpecification Specification(QuerySpecification query, QueryScope? outer, NameEnvironment names)
    {
        var sources = new List<BoundSource>();
        // A hint on one join fixes the order of every join, so it counts for each source of the FROM. A statement asks the same of
        // all of itself (ScanHint.InStatement); here it is for a view or a function, which has no statement of its own.
        var references = query.FromClause?.TableReferences ?? [];
        var scanned = references.Any(ScanHint.InJoins);
        foreach (var reference in references)
            AddSources(new Adding(sources, outer, names, scanned: scanned), reference, optionalSideOf: null);
        var scope = new QueryScope(outer, sources, names);
        return new BoundSpecification(query, scope, Names(query, scope));
    }

    /// <summary>
    /// The name SQL Server gives a select-list column: its alias, <c>$action</c> for MERGE's action (observed:
    /// Merge_action_is_an_nvarchar_10), a column reference's last part, or for <c>$IDENTITY</c> the name of the identity column
    /// of the table it reads; null for any other expression without an alias.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Parentheses around a column and a unary plus before it change nothing, however many and in any order (observed:
    /// A_column_in_parentheses_keeps_its_name, A_column_in_parentheses_is_a_for_json_key_of_its_name,
    /// A_column_after_a_unary_plus_keeps_its_name), but around an expression they give no name either
    /// (An_expression_in_parentheses_has_no_name). A column with <c>COLLATE</c> is an expression, so it has none, in parentheses or
    /// not, even with the collation it has already (A_column_with_collate_has_no_name_in_parentheses_or_not).
    /// </para>
    /// <para>
    /// <c>$IDENTITY</c> and <c>$ROWGUID</c> are named after the column they stand for, which the table gives, never after their
    /// qualifier (observed: Identity_is_named_after_the_tables_identity_column, Rowguid_is_named_after_the_tables_rowguidcol).
    /// The model records a table's identity column, so <c>$IDENTITY</c> of a table is named; of anything else (a view, a
    /// derived table, an outer query's table bare), and <c>$ROWGUID</c>, whose column the model doesn't record, are left
    /// unnamed, which claims nothing of the result.
    /// </para>
    /// </remarks>
    /// <param name="column">The column.</param>
    /// <param name="scope">The scope of the query whose select list it is in.</param>
    public string? ColumnName(SelectScalarExpression column, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(scope);
        if (column.ColumnName is null && Reference(column.Expression) is { ColumnType: ColumnType.PseudoColumnIdentity } identity)
            return IdentityOf(identity, scope)?.Name;
        return ColumnName(column);
    }

    /// <summary>
    /// Whether <paramref name="reference"/>, without an alias, is named after a column of what it reads that the model doesn't
    /// record, so that it has a name haruspex doesn't know: <c>$IDENTITY</c> where <see cref="ColumnName(SelectScalarExpression,
    /// QueryScope)"/> finds no identity column, <c>$ROWGUID</c>, and a graph table's <c>$node_id</c>, <c>$edge_id</c>,
    /// <c>$from_id</c> and <c>$to_id</c>, which the server names after a column it names when it creates the table
    /// (<c>$node_id_</c> and 32 hex digits it chooses), in neither a folder nor a DACPAC (observed:
    /// A_graph_pseudo_column_without_an_alias_is_named_after_a_column_the_server_names_when_it_creates_the_table).
    /// </summary>
    /// <param name="reference">The select-list expression's column reference (<see cref="Reference"/>), or null.</param>
    public static bool NamedAfterAnUnrecordedColumn(ColumnReferenceExpression? reference) => reference?.ColumnType is
        ColumnType.PseudoColumnIdentity or ColumnType.PseudoColumnRowGuid
        or ColumnType.PseudoColumnGraphNodeId or ColumnType.PseudoColumnGraphEdgeId or ColumnType.PseudoColumnGraphFromId or ColumnType.PseudoColumnGraphToId;

    /// <summary>
    /// The name a select-list column has whatever its query reads (<see cref="ColumnName(SelectScalarExpression, QueryScope)"/>):
    /// its alias, <c>$action</c>, or a regular column reference's last part; null for any other expression without an alias,
    /// <c>$IDENTITY</c>, <c>$ROWGUID</c> and a graph table's pseudo-columns included.
    /// </summary>
    /// <param name="column">The column.</param>
    public static string? ColumnName(SelectScalarExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.ColumnName?.Value ?? Reference(column.Expression) switch
        {
            { ColumnType: ColumnType.PseudoColumnAction } => "$action",
            { ColumnType: ColumnType.Regular } regular => regular.MultiPartIdentifier?.Identifiers[^1].Value,
            _ => null,
        };
    }

    /// <summary>
    /// The column reference a select-list expression is, as SQL Server reads it: the expression, or what its parentheses and
    /// unary pluses hold, when that is a column reference with no <c>COLLATE</c> on it or on any of them; null for any other. The
    /// one rule for a result set's name and <c>FOR JSON</c>'s key (<see cref="ColumnName(SelectScalarExpression, QueryScope)"/>),
    /// and for the bare columns <c>FOR JSON AUTO</c> nests by.
    /// </summary>
    /// <param name="expression">The select-list expression.</param>
    public static ColumnReferenceExpression? Reference(ScalarExpression? expression) => expression switch
    {
        ParenthesisExpression { Collation: null } parenthesis => Reference(parenthesis.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } plus => Reference(plus.Expression),
        ColumnReferenceExpression { Collation: null } column => column,
        _ => null,
    };

    /// <summary>
    /// The identity column <c>$IDENTITY</c> reads: of the table its qualifier names, in the innermost scope that has a source of
    /// that name, as a column's qualifier binds; bare, of the one table of its own query's sources that has one, when every
    /// source is a table. Null when it reads anything else, or nothing for certain: SQL Server refuses a bare one that two
    /// sources could mean (209), and one of a table without an identity column (207) (observed:
    /// Identity_of_two_tables_or_of_none_is_refused).
    /// </summary>
    private Column? IdentityOf(ColumnReferenceExpression identity, QueryScope scope)
    {
        static Column? Of(BoundSource source) =>
            source.Target is TableTarget { Table: var table } && table.Columns.Where(c => c.IsIdentity).ToList() is [var only] ? only : null;

        if (identity.MultiPartIdentifier is { Identifiers: { Count: > 0 and <= 3 } qualifier })
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                // A source the collation only may take for the qualifier gives no claim: another further out may be the one.
                var named = SourcesNamedBy([.. qualifier], s.Sources);
                if (named.Count > 0)
                    return named is [{ Match: NameMatch.Same } one] ? Of(one.Source) : null;
            }

            return null;
        }

        return scope.Sources.All(s => s.Target is TableTarget) && scope.Sources.Select(Of).OfType<Column>().ToList() is [var single] ? single : null;
    }

    /// <summary>
    /// A query's columns' names (<see cref="ColumnName(SelectScalarExpression, QueryScope)"/>), a star's being its columns'; null
    /// when a star can't be expanded.
    /// </summary>
    private EquatableArray<string?>? Names(QuerySpecification query, QueryScope scope)
    {
        var names = new List<string?>();
        foreach (var element in query.SelectElements)
        {
            switch (element)
            {
                case SelectScalarExpression scalar:
                    names.Add(ColumnName(scalar, scope));
                    break;
                case SelectStarExpression star when Star(star, scope) is ExpandedStar { Columns: var columns }:
                    names.AddRange(columns.Select(c => c.Name));
                    break;
                case SelectStarExpression:
                    return null;
            }
        }

        return [.. names];
    }

    // ---- SELECT * -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// What <c>*</c>, <c>alias.*</c> or <c>schema.table.*</c> stands for: each source's columns in order, a table's in the order declared (observed:
    /// A_star_gives_a_tables_columns_in_column_id_order) and a relation's as it names them. A table's star leaves out a hidden
    /// period column (observed: A_star_leaves_out_hidden_period_columns), and a table with a column set gives the set in place of
    /// its sparse columns (observed: A_column_set_stands_for_its_sparse_columns_in_star). It is bound where the query is, against
    /// the tables as the project defines them (decision 0047), and against a temporary table's columns as the walk knows them
    /// at the statement.
    /// </summary>
    /// <param name="star">The star.</param>
    /// <param name="scope">The scope of the query whose select list it is in.</param>
    public StarExpansion Star(SelectStarExpression star, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(star);
        ArgumentNullException.ThrowIfNull(scope);
        IEnumerable<BoundSource> sources = scope.Sources;

        // Observed: A_star_without_from_is_refused (263, when the module is created), so it never returns a row.
        if (scope.Sources.Count == 0)
            return Unexpanded(BindingProblemKind.UnsupportedStar, "A star needs a FROM, and SQL Server refuses one without it.", star);
        if (star.Qualifier is { } qualifier)
        {
            var text = string.Join('.', qualifier.Identifiers.Select(i => i.Value));
            if (qualifier.Identifiers.Count > 2)
                return Unexpanded(BindingProblemKind.UnsupportedStar, $"{text}.* names its database, which is not modelled yet.", star);

            // By alias, table name or full name, as a column's qualifier (observed: An_alias_hides_a_tables_full_name, Msg 107).
            // One the collation takes for the qualifier, or else the one it may take for it: if that one isn't, the star fails.
            var named = SourcesNamedBy([.. qualifier.Identifiers], scope.Sources);
            var surely = named.Where(n => n.Match == NameMatch.Same).ToList();
            var chosen = surely.Count > 0 ? surely : named;
            if (chosen.Count != 1)
                return Unexpanded(BindingProblemKind.UnresolvedColumn, $"{text}.* names no one source of this query.", star);
            sources = [chosen[0].Source];
        }

        return Columns(sources, star);
    }

    /// <summary>
    /// Every column of <paramref name="sources"/>, in order, as <c>*</c> over them gives them (<see cref="Star"/>): what a
    /// star stands for, and what a <c>PIVOT</c> or <c>UNPIVOT</c> reads from its input.
    /// </summary>
    /// <param name="sources">The sources.</param>
    /// <param name="star">Where the columns are read: the star, or the operator.</param>
    private StarExpansion Columns(IEnumerable<BoundSource> sources, TSqlFragment star)
    {
        var columns = new List<StarColumn>();
        foreach (var source in sources)
        {
            switch (source.Target)
            {
                case TableTarget { Table: { IsGraph: true } table }:
                    // Observed: A_graph_tables_star_adds_pseudo_columns_named_by_the_server ($node_id_ and a suffix SQL Server
                    // generates when it creates the table), so their names are not in the project.
                    return Unexpanded(BindingProblemKind.UnsupportedStar, $"{table.Name} is a graph table, whose * adds pseudo-columns named by the server when it creates the table.", star);
                case TableTarget { Table: var table }:
                    columns.AddRange(Starred(table).Select(c => Column(c.Column.Name, table.Columns.Select(t => t.Name), table.Name.ToString(), () => new TableColumn(source, table, c.Column))));
                    break;
                case RelationTarget { Relation: OpenJsonCall { Columns: { } given } openJson }:
                    // By position: two of one name are both given (observed: Openjson_gives_two_columns_of_one_name_and_a_name_reads_the_first).
                    columns.AddRange(given.Select((name, i) => new StarColumn(name, new RelationColumn(source, openJson, i))));
                    break;
                case RelationTarget { Relation: PseudoTable { Written: { } written } pseudo }:
                    columns.AddRange(Starred(written).Select(c => Column(c.Column.Name, written.Columns.Select(t => t.Name), pseudo.Name, () => new RelationColumn(source, pseudo, c.Ordinal))));
                    break;
                case RelationTarget { Relation: TableVariable { Declaration: var declared } variable }:
                    columns.AddRange(Starred(declared).Select(c => Column(c.Column.Name, declared.Columns.Select(t => t.Name), variable.Name, () => new RelationColumn(source, variable, c.Ordinal))));
                    break;
                case RelationTarget { Relation: { Columns: { } names } relation }:
                    columns.AddRange(names.Select((n, i) => Column(n, names, relation.Name, () => new RelationColumn(source, relation, i))));
                    break;
                case RelationTarget:
                    return new UnlistedStar(source);
                case UnresolvedTarget { Problem: var problem }:
                    return new UnexpandedStar(problem);
            }
        }

        return new ExpandedStar([.. columns]);

        // A star reads every column, so one whose name another's differs from only in case is unknown, as a reference to it is.
        StarColumn Column(string name, IEnumerable<string> all, string relation, Func<Resolution> bound) =>
            new(name, all.Where(c => Model.Names.Compare(c, name) == NameMatch.Same).ToList() is { Count: > 1 } variants ? InCase(relation, variants, At(star), Model.Names) : bound());
    }

    /// <summary>
    /// The columns a table's or a table variable's star gives, in order, each with its place among the declared columns: all but
    /// a hidden one, and, when the table has a column set, all but its sparse columns, which the set stands for.
    /// </summary>
    private static IEnumerable<(Column Column, int Ordinal)> Starred(ITable table)
    {
        var columnSet = table.Columns.Any(c => c.IsColumnSet);
        return table.Columns.Select((c, i) => (c, i)).Where(c => !c.c.IsHidden && !(columnSet && c.c.IsSparse));
    }

    private UnexpandedStar Unexpanded(BindingProblemKind kind, string detail, TSqlFragment star) => new(Problem(kind, detail, At(star)));

    private static BindingProblem Problem(BindingProblemKind kind, string detail, SourceLocation at) => new(kind, detail, at);

    private SourceLocation At(TSqlFragment fragment) => source.At(fragment);
}
