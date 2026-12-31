using Haruspex.Collections;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// The refusals of a definition's own text, in the order SQL Server reports them (decision 0232).
public sealed partial class Binder
{
    /// <summary>
    /// The first refusal of <paramref name="definition"/>'s own text that the collation surely makes one, in the order SQL Server
    /// reports them; null when there is none. Each check is a <c>WITH</c> that names a CTE twice (239), or a CTE, derived table
    /// or <c>VALUES</c> list whose columns are not each named once (<see cref="ModuleRefusal.OfDerived"/>,
    /// <see cref="ModuleRefusal.OfValues"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order is observed (<c>Where_several_derived_tables_are_refused_the_server_reports_one_first</c>,
    /// <c>A_procedure_is_refused_for_a_derived_table_wherever_it_stands_unless_its_names_wait_until_it_runs</c>): the statements in
    /// order, after a <c>RETURN</c> too; in a statement, its <c>WITH</c>'s CTEs in order, a repeated name before that CTE's query
    /// and an earlier CTE's own refusal before it; in a query, its <c>FROM</c> (its sources left to right, an <c>ON</c> after
    /// its join's sides), <c>WHERE</c>, <c>GROUP BY</c>, <c>HAVING</c>, the select list, <c>ORDER BY</c>; in an <c>UPDATE</c> or
    /// <c>DELETE</c>, its <c>FROM</c> and <c>WHERE</c> before its <c>SET</c>. A relation's contents come before its own columns.
    /// So each check is keyed by the clause it stands in, in each query around it, outermost first, and then by where it ends;
    /// a repeated CTE name by where that CTE starts.
    /// </para>
    /// <para>
    /// Each derived table and <c>VALUES</c> list is bound on its own, with the statement's CTEs and the body's declarations in
    /// force: only its names count, and a name it takes from outside it, through <c>APPLY</c> or a correlation, is its last part
    /// whatever it binds to. A star it can't expand there leaves its names unknown, and nothing is said of it.
    /// </para>
    /// </remarks>
    /// <param name="definition">A view's or inline function's query, or a module's or query file's statements.</param>
    /// <param name="declarations">What the body declares, or null for none.</param>
    /// <param name="more">Refusals of the body found elsewhere, each in its place in the order.</param>
    /// <param name="unread">
    /// The clauses of the body the server doesn't read, what an <c>UPDATE</c> sets through a target that can't take the write among them (observed:
    /// <c>UnreadAssignmentObservationTests</c>): nothing inside one is checked, but for <see cref="PlacedRefusal.OfAnUnreadClause"/>.
    /// </param>
    /// <param name="own">Whether a statement's own document is checked too, as in a query file (<see cref="ForQueries.Of"/>).</param>
    private ModuleRefusal? FirstRefusal(TSqlFragment definition, BodyDeclarations? declarations, IReadOnlyList<PlacedRefusal>? more = null, IReadOnlySet<TSqlFragment>? unread = null, bool own = false)
    {
        var found = new Checked();
        definition.Accept(found);
        var start = declarations is null ? NameEnvironment.Empty : NameEnvironment.Empty.WithDeclarations(declarations);
        var checks = new List<(List<int> Key, Func<ModuleRefusal?> Check)>();

        // The statement a fragment is in, innermost, and the names in force there.
        TSqlStatement? StatementOf(TSqlFragment fragment) =>
            found.Statements.Where(s => Contains(s, fragment)).MaxBy(s => s.StartOffset);
        NameEnvironment NamesAt(TSqlStatement? statement) =>
            statement is StatementWithCtesAndXmlNamespaces { WithCtesAndXmlNamespaces: { } with } ? BindWith(with, start).Names : start;
        ModuleRefusal Alone(PlacedRefusal placed) =>
            placed.Why.OverMissingFunctions && (StatementOf(placed.At) is not { } own || CallsAFunction(own)
                || found.Statements.OfType<DeclareTableVariableStatement>().Any(CallsAFunction)
                || found.WithClauses.Concat<TSqlFragment>(found.Statements.OfType<MergeStatement>()).Any(f => f.StartOffset < own.StartOffset && CallsAFunction(f)))
                ? placed.Why with { OverMissingFunctions = false }
                : placed.Why;
        ModuleRefusal? Placed(ModuleRefusal? refused, TSqlFragment at) =>
            refused is null ? null : refused with { Statement = StatementOf(at) is { } statement ? At(statement) : null };

        foreach (var with in found.WithClauses)
        {
            if (RepeatedCte.Of(with, Model.Names) is { Refused: true } repeated)
                checks.Add((Key(repeated.At, repeated.At.StartOffset, found), () => Placed(new ModuleRefusal(repeated.Why, "rename one of the two") { RepeatsCte = true }, with)));
            var statement = StatementOf(with);
            for (var i = 0; i < with.CommonTableExpressions.Count; i++)
            {
                var cte = with.CommonTableExpressions[i];
                var index = i;
                checks.Add((Key(cte, End(cte), found), () => Placed(Cte(with, index, start), cte)));
            }
        }

        bool IsRead(TSqlFragment fragment) => unread?.Any(u => Contains(u, fragment)) != true;

        foreach (var derived in found.Derived.Where(IsRead))
            checks.Add((Key(derived, End(derived), found), () => Placed(Derived(derived, NamesAt(StatementOf(derived))), derived)));

        foreach (var values in found.Values.Where(IsRead))
        {
            var rows = values.RowValues.Select(r => r.ColumnValues.Count).ToList();
            checks.Add((Key(values, End(values), found), () => Placed(ModuleRefusal.OfValues(values.Alias?.Value ?? "", [.. values.Columns.Select(c => c.Value)], rows, Model.Names), values)));
        }

        foreach (var json in ForQueries.Of(definition, own).Where(q => q.Clause is JsonForClause && ModuleRefusal.ObservedAt(Model.CompatibilityLevel) && IsRead(q.Syntax)))
            checks.Add((Key(json.Syntax, End(json.Syntax), found), () => Placed(JsonNames(json, NamesAt(StatementOf(json.Syntax))), json.Syntax)));

        var unsaid = more?.Any(p => p.Anywhere) == true;
        foreach (var placed in (more ?? []).Where(p => p.OfAnUnreadClause || IsRead(p.At)))
            checks.Add((Key(placed.At, placed.Offset, found, placed.StoredBy), () => placed.Unsaid ? Pass() : Placed(Alone(placed), placed.At)));

        // A place where the server may refuse the module, which is one of the checks: a refusal after it isn't surely the first, and is said so.
        ModuleRefusal? Pass()
        {
            unsaid = true;
            return null;
        }

        // Refusals of one place keep the order they were given in: an inner expression's before one around it that ends there too.
        var first = checks.OrderBy(c => c.Key, Comparer<List<int>>.Create(Compare)).Select(c => c.Check()).FirstOrDefault(r => r is not null);
        return unsaid ? first?.AfterAnother() : first;
    }

    /// <summary>What refuses the CTE at <paramref name="index"/> of <paramref name="with"/> for its columns.</summary>
    private ModuleRefusal? Cte(WithCtesAndXmlNamespaces with, int index, NameEnvironment names)
    {
        var cte = with.CommonTableExpressions[index];
        return OfRelation("CTE", cte.ExpressionName.Value, cte.Columns, BindWith(with, names).Ctes[index].Query);
    }

    /// <summary>What refuses <paramref name="derived"/> for its columns, its query bound on its own with <paramref name="names"/> in force.</summary>
    private ModuleRefusal? Derived(QueryDerivedTable derived, NameEnvironment names) =>
        OfRelation("derived table", derived.Alias?.Value ?? "", derived.Columns, Bind(derived.QueryExpression, null, names));

    /// <summary>
    /// What refuses a module for a derived table's or CTE's columns over <paramref name="query"/>. Its <c>FOR JSON</c>'s names are
    /// checked first, at the query (<see cref="JsonNames"/>), so where they aren't known, or the level is one
    /// not observed, nothing is said of its columns, whose error may come after.
    /// </summary>
    private ModuleRefusal? OfRelation(string relation, string name, IList<Identifier> columns, BoundQuery query) =>
        ForClauses.Of(query.Syntax) is JsonForClause && (KnownNames(query) is null || !ModuleRefusal.ObservedAt(Model.CompatibilityLevel))
            ? null
            : ModuleRefusal.OfDerived(relation, name, [.. columns.Select(c => c.Value)], Known(query, query.RelationNames), Model.Names);

    /// <summary>
    /// What refuses a module for the names of the <c>FOR JSON</c> query <paramref name="json"/> (<see cref="ModuleRefusal.OfJson"/>). Nothing
    /// is said where they aren't known, a name a deployment changes among them, nor of <c>AUTO</c> over no table, which is refused before
    /// its names are read (13600, <see cref="ForQueries.NoTables"/>), nor of <c>AUTO</c> on a set operation, which may be.
    /// </summary>
    private ModuleRefusal? JsonNames(ForQuery json, NameEnvironment names)
    {
        var auto = ForQueries.IsAuto(json.Clause);
        if (auto && (json.Combined || ForQueries.NoTables(json.Query) is not null))
            return null;
        var query = Bind(json.Query, null, names);
        return KnownNames(query) is { } keys && !keys.Any(k => k is not null && SqlcmdVariableReference.FirstIn(k) is not null)
            ? ModuleRefusal.OfJson(json.Shown(At(json.Syntax)), keys, auto)
            : null;
    }

    /// <summary>
    /// The names of a query's columns, null for one without a name; null altogether where one of them isn't known, as a star's that can't be expanded.
    /// </summary>
    /// <param name="query">The query, or a set operation, whose names are its first query's.</param>
    public static EquatableArray<string?>? KnownNames(BoundQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Known(query, query.Names);
    }

    /// <summary>
    /// <paramref name="names"/>, a query's own (<see cref="BoundQuery.Names"/>) or as a relation has them (<see cref="BoundQuery.RelationNames"/>,
    /// one without a name for <c>FOR XML</c> or <c>FOR JSON</c>), unless one of its columns has a name binding doesn't give: one named after a column the model doesn't record
    /// (<see cref="NamedAfterAnUnrecordedColumn"/>), or <c>IDENTITYCOL</c> or <c>ROWGUIDCOL</c>, which the server names after the
    /// column it reads; or one with an empty alias, which the server refuses with an error of its own (1038), not modelled here.
    /// </summary>
    private static EquatableArray<string?>? Known(BoundQuery query, EquatableArray<string?>? names) =>
        FirstQuery(query.Syntax) is QuerySpecification first
        && first.SelectElements.OfType<SelectScalarExpression>().Any(c => c.ColumnName is { Value: "" }
            || (c.ColumnName is null && (NamedAfterAnUnrecordedColumn(Reference(c.Expression)) || Reference(c.Expression)?.ColumnType is ColumnType.IdentityCol or ColumnType.RowGuidCol)))
            ? null
            : names;

    /// <summary>
    /// Where a check at <paramref name="offset"/> stands in the server's order: for each query or write
    /// around <paramref name="node"/>, outermost first, where it starts and the rank of the clause the node is in; then the offset.
    /// What <paramref name="storedBy"/> stores has a rank of its own there (<see cref="PlacedRefusal.StoredBy"/>).
    /// </summary>
    private static List<int> Key(TSqlFragment node, int offset, Checked found, DataModificationSpecification? storedBy = null)
    {
        var key = new List<int>();
        foreach (var around in found.Clauses.Where(c => !ReferenceEquals(c, node) && Contains(c, node)).OrderBy(c => c.StartOffset))
        {
            key.Add(around.StartOffset);
            key.Add(ReferenceEquals(around, storedBy) ? RankOfStoring(storedBy) : Rank(around, node.StartOffset));
        }

        key.Add(offset);
        return key;
    }

    /// <summary>The rank of a write's storing of its values: after every one of them, and before its <c>OUTPUT</c>.</summary>
    private static int RankOfStoring(DataModificationSpecification write) => write is MergeSpecification ? 11 : 6;

    /// <summary>The rank of the clause of <paramref name="around"/> that the offset is in, in the order the server checks them (observed: <c>RefusedOperatorObservationTests</c>).</summary>
    private static int Rank(TSqlFragment around, int offset)
    {
        bool In(TSqlFragment? clause) => clause is not null && clause.StartOffset <= offset && offset < End(clause);
        return around switch
        {
            QuerySpecification query when In(query.FromClause) => 1,
            QuerySpecification query when In(query.WhereClause) => 2,
            QuerySpecification query when In(query.GroupByClause) => 3,
            QuerySpecification query when In(query.HavingClause) => 4,

            // Used or not (observed: A_named_window_compares_what_it_is_defined_with_where_a_function_uses_it).
            QuerySpecification query when In(query.WindowClause) => 5,
            QuerySpecification query when query.SelectElements.Any(In) => 6,
            QuerySpecification query when In(query.OrderByClause) => 7,
            QuerySpecification => 8,

            // The number of rows a FETCH gives is checked before the OFFSET's, which is written first (observed: RefusedClauseObservationTests).
            OffsetClause clause => In(clause.FetchExpression) ? 1 : 2,
            UpdateSpecification update when In(update.FromClause) => 1,
            UpdateSpecification update when In(update.WhereClause) => 2,
            UpdateSpecification update when In(update.TopRowFilter) => 3,
            UpdateSpecification update when update.SetClauses.Any(In) => 5,
            DeleteSpecification delete when In(delete.FromClause) => 1,
            DeleteSpecification delete when In(delete.WhereClause) => 2,
            DeleteSpecification delete when In(delete.TopRowFilter) => 3,
            InsertSpecification insert when In(insert.Target) || insert.Columns.Any(In) => 0,
            InsertSpecification insert when In(insert.InsertSource) => 1,
            InsertSpecification insert when In(insert.TopRowFilter) => 3,
            MergeSpecification merge => InMerge(merge),
            _ => 7,
        };

        // Every WHEN's condition before what any WHEN writes, and in each of the two by what the WHEN is of, not as they are written.
        int InMerge(MergeSpecification merge)
        {
            if (In(merge.Target))
                return 0;
            if (In(merge.TableReference))
                return 1;
            if (In(merge.SearchCondition))
                return 2;
            if (In(merge.TopRowFilter))
                return 6;

            // The clause as a whole, where a column set or named twice is placed (264), comes before what any WHEN writes.
            if (merge.ActionClauses.Any(c => c.Action?.StartOffset == offset))
                return 7;
            return merge.ActionClauses.FirstOrDefault(In) switch
            {
                { Condition: MergeCondition.Matched } clause => In(clause.SearchCondition) ? 3 : 9,
                { Condition: MergeCondition.NotMatched or MergeCondition.NotMatchedByTarget } clause => In(clause.SearchCondition) ? 4 : 8,
                { Condition: MergeCondition.NotMatchedBySource } clause => In(clause.SearchCondition) ? 5 : 10,
                _ => 12,
            };
        }
    }

    private static int Compare(List<int> a, List<int> b)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            if (a[i] != b[i])
                return a[i].CompareTo(b[i]);
        }

        return a.Count.CompareTo(b.Count);
    }

    private static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    private static bool Contains(TSqlFragment outer, TSqlFragment inner) => outer.StartOffset <= inner.StartOffset && End(inner) <= End(outer);

    /// <summary>What a definition holds that its own refusals are found in, and what orders them.</summary>
    private sealed class Checked : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        public List<TSqlFragment> Clauses { get; } = [];

        public List<WithCtesAndXmlNamespaces> WithClauses { get; } = [];

        public List<QueryDerivedTable> Derived { get; } = [];

        public List<InlineDerivedTable> Values { get; } = [];

        public override void Visit(TSqlStatement node) => Statements.Add(node);

        public override void Visit(QuerySpecification node) => Clauses.Add(node);

        public override void Visit(OffsetClause node) => Clauses.Add(node);

        public override void Visit(UpdateSpecification node) => Clauses.Add(node);

        public override void Visit(DeleteSpecification node) => Clauses.Add(node);

        public override void Visit(InsertSpecification node) => Clauses.Add(node);

        public override void Visit(MergeSpecification node) => Clauses.Add(node);

        public override void Visit(WithCtesAndXmlNamespaces node) => WithClauses.Add(node);

        public override void Visit(QueryDerivedTable node) => Derived.Add(node);

        public override void Visit(InlineDerivedTable node) => Values.Add(node);
    }
}
