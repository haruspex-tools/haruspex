using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Gives each expression of a module's text, in the scope SQL Server binds it in, to the checks the server makes when it creates the
/// module (<see cref="ICreateCheck"/>): reached or not, read or not, since it binds the whole text (observed:
/// <c>RefusedOperatorObservationTests</c>).
/// </summary>
/// <remarks>
/// <para>
/// Only the statements named here are read: the queries and writes, and the expressions of <c>SET</c>, <c>DECLARE</c> (a table variable's included), <c>IF</c>, <c>WHILE</c>,
/// <c>PRINT</c> and <c>RETURN</c>, each seen to be refused at CREATE. What any other statement holds is not given, as <c>CREATE
/// TABLE</c>'s expressions, which the server leaves until the statement runs, or dynamic SQL.
/// </para>
/// <para>
/// A name that may not be there leaves the types over it unknown, so nothing is found of them; whether such a name comes first,
/// and the server then defers the statement, is the reader's question (<see cref="FoundRefusal.Sure"/>).
/// </para>
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="checks">The checks.</param>
internal sealed class ExpressionsAtCreate(OperandTypes types, Binder binder, IReadOnlyList<ICreateCheck> checks)
{
    private readonly List<PlacedRefusal> found = [];

    /// <summary>What the checks find in a view's or inline function's query.</summary>
    /// <param name="select">The query.</param>
    /// <param name="names">Its parameters, or nothing.</param>
    public IReadOnlyList<PlacedRefusal> Of(SelectStatement select, NameEnvironment names)
    {
        Statement(select, names);
        return Ordered();
    }

    /// <summary>What the checks find in a table's computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s.</summary>
    /// <param name="table">A table, or the one a function returns.</param>
    public IReadOnlyList<PlacedRefusal> Of(ITable table)
    {
        Definition(table);
        return Ordered();
    }

    /// <summary>What the checks find in a body's statements.</summary>
    /// <param name="statements">The statements.</param>
    /// <param name="names">Its declarations, and a trigger's <c>inserted</c> and <c>deleted</c>.</param>
    public IReadOnlyList<PlacedRefusal> Of(StatementList statements, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(statements);
        foreach (var statement in statements.Statements)
            Statement(statement, names);
        return Ordered();
    }

    /// <summary>What was found, an inner expression before one around it that ends where it does.</summary>
    private List<PlacedRefusal> Ordered() => [.. found.OrderBy(f => f.Offset).ThenByDescending(f => f.At.StartOffset)];

    // ---- statements --------------------------------------------------------------------------------------------------------

    private void Statement(TSqlStatement? statement, NameEnvironment names)
    {
        switch (statement)
        {
            case BeginEndBlockStatement block:
                Each(block.StatementList);
                break;
            case TryCatchStatement attempt:
                Each(attempt.TryStatements);
                Each(attempt.CatchStatements);
                break;
            case IfStatement branch:
                Expressions(names, branch.Predicate);
                Statement(branch.ThenStatement, names);
                Statement(branch.ElseStatement, names);
                break;
            case WhileStatement loop:
                Expressions(names, loop.Predicate);
                Statement(loop.Statement, names);
                break;
            case SetVariableStatement { CursorDefinition.Select: { } select }:
                Statement(select, names);
                break;
            case SetVariableStatement set:
                Expressions(names, set);
                break;
            case DeclareVariableStatement declare:
                Expressions(names, [.. declare.Declarations.Where(d => d.Value is not null)]);
                break;
            case DeclareCursorStatement { CursorDefinition.Select: { } select }:
                Statement(select, names);
                break;
            case DeclareTableVariableStatement declare:
                if (Binder.DeclaredBy(declare, names) is { } declared)
                    Definition(declared);
                break;
            case PrintStatement or ReturnStatement:
                Expressions(names, statement);
                break;
            case SelectStatement { QueryExpression: { } query } select:
                Query(binder.Bind(query, null, With(select.WithCtesAndXmlNamespaces, names)));
                break;
            case InsertStatement { InsertSpecification: var insert } inserting:
                Insert(insert, With(inserting.WithCtesAndXmlNamespaces, names));
                break;
            case UpdateStatement { UpdateSpecification: var update } updating:
                Update(update, With(updating.WithCtesAndXmlNamespaces, names));
                break;
            case DeleteStatement { DeleteSpecification: var delete } deleting:
                Delete(delete, With(deleting.WithCtesAndXmlNamespaces, names));
                break;
            case MergeStatement { MergeSpecification: var merge } merging:
                Merge(merge, With(merging.WithCtesAndXmlNamespaces, names));
                break;
        }

        void Each(StatementList? statements)
        {
            foreach (var inner in statements?.Statements ?? [])
                Statement(inner, names);
        }
    }

    /// <summary>The names in force in a statement, with its CTEs, whose queries are given whether or not anything reads them.</summary>
    private NameEnvironment With(WithCtesAndXmlNamespaces? with, NameEnvironment names)
    {
        var bound = types.Bind(with, names, binder);
        foreach (var cte in bound.Ctes)
            Query(cte.Query);
        return bound.Names;
    }

    /// <summary>
    /// The first refusal among the expressions a table's definition holds, read over the table's own row: the server checks its computed
    /// columns before the rest (observed: <c>RefusedOperatorObservationTests</c>).
    /// </summary>
    private void Definition(ITable table)
    {
        SourceTarget? target = table switch
        {
            Table permanent => new TableTarget(permanent),
            DeclaredTable declared => new RelationTarget(new TableVariable(declared)),
            _ => null,
        };
        if (target is null)
            return;
        var row = QueryScope.OfRow(new BoundSource(null, target, null, new NamedTableReference()), NameEnvironment.Empty);
        var before = found.ToList();
        found.Clear();
        Expressions(row, [.. table.Columns.Select(c => c.ComputedExpression)]);
        if (found.Count == 0)
            Expressions(row, [.. table.Columns.Select(c => c.Default), .. (table as Table)?.Defaults ?? [], .. table.Checks.Select(c => c.Expression)]);
        var first = Ordered().FirstOrDefault();
        found.Clear();
        found.AddRange(before);
        if (first is not null)
            found.Add(first);
    }

    private void Insert(InsertSpecification insert, NameEnvironment names)
    {
        Expressions(names, insert.TopRowFilter);
        switch (insert.InsertSource)
        {
            case SelectInsertSource { Select: { } query }:
                Query(binder.Bind(query, null, names));
                break;
            case ValuesInsertSource values:
                Expressions(names, [.. values.RowValues]);
                break;
        }

        Output(insert, null, null, names);
    }

    private void Update(UpdateSpecification update, NameEnvironment names)
    {
        var bound = binder.BindUpdate(update, names).Scope;
        From(update.FromClause, bound);
        Expressions(bound, update.WhereClause, update.TopRowFilter);
        Assignments(update.SetClauses, bound, binder.WrittenTable(update.Target, update.FromClause, names));
        Output(update, update.FromClause, update.WhereClause?.SearchCondition, names);
    }

    private void Delete(DeleteSpecification delete, NameEnvironment names)
    {
        var from = delete.FromClause ?? new FromClause { TableReferences = { delete.Target } };
        if (binder.Bind(new QuerySpecification { FromClause = from }, null, names) is BoundSpecification { Scope: var bound })
        {
            From(from, bound);
            Expressions(bound, delete.WhereClause, delete.TopRowFilter);
        }

        Output(delete, delete.FromClause, delete.WhereClause?.SearchCondition, names);
    }

    private void Merge(MergeSpecification merge, NameEnvironment names)
    {
        var bound = binder.BindMerge(merge, names).Scope;
        Sources(bound);
        Joins(merge.TableReference, bound);
        Expressions(bound, [merge.SearchCondition, merge.TopRowFilter]);
        foreach (var clause in merge.ActionClauses)
        {
            Expressions(bound, clause.SearchCondition);
            switch (clause.Action)
            {
                case UpdateMergeAction update:
                    Assignments(update.SetClauses, bound, binder.WrittenTable(merge.Target, null, names));
                    break;
                case InsertMergeAction { Source: { } values }:
                    Expressions(bound, [.. values.RowValues]);
                    break;
            }
        }

        Output(merge, null, null, names);
    }

    private void Assignments(IList<SetClause> clauses, QueryScope bound, ITable? written)
    {
        var visitor = new Nodes(this, new CreateScope(bound, binder, types, written));
        foreach (var clause in clauses)
            clause.Accept(visitor);
    }

    /// <summary>A write's <c>OUTPUT</c>, whose <c>inserted</c> and <c>deleted</c> have the target's columns where it is one table.</summary>
    private void Output(DataModificationSpecification write, FromClause? from, BooleanExpression? where, NameEnvironment names)
    {
        var written = binder.WrittenTable(write.Target, from, names);
        Collections.EquatableArray<string>? columns = written is null ? null : [.. written.Columns.Select(c => c.Name)];
        foreach (var (clause, list) in new (TSqlFragment?, IList<SelectElement>?)[] { (write.OutputClause, write.OutputClause?.SelectColumns), (write.OutputIntoClause, write.OutputIntoClause?.SelectColumns) })
        {
            if (clause is not null && list is not null)
                Expressions(binder.BindOutput(write, clause, list, from, where, names, columns, columns, written).Query.Scope, [.. list]);
        }
    }

    // ---- queries -----------------------------------------------------------------------------------------------------------

    private void Query(BoundQuery query)
    {
        switch (query)
        {
            case BoundSetOperation set:
                Query(set.First);
                Query(set.Second);
                break;
            case BoundParenthesis parenthesis:
                Query(parenthesis.Inner);
                break;
            case BoundSpecification { Query: var specification, Scope: var bound }:
                From(specification.FromClause, bound);
                Expressions(
                    bound,
                    [
                        specification.WhereClause, specification.GroupByClause, specification.HavingClause, specification.TopRowFilter, specification.WindowClause, specification.OffsetClause,
                        .. specification.SelectElements,

                        // A name of the select list is that column, before any source's.
                        .. (specification.OrderByClause?.OrderByElements ?? []).Where(e => !StatementNames.NamesSelectListColumn(specification, e.Expression)),
                    ]);
                break;
        }
    }

    private void From(FromClause? from, QueryScope bound)
    {
        Sources(bound);
        foreach (var reference in from?.TableReferences ?? [])
            Joins(reference, bound);
    }

    /// <summary>What a scope's sources hold: a derived table's query, a <c>VALUES</c> list's rows, a call's arguments.</summary>
    private void Sources(QueryScope bound)
    {
        foreach (var source in bound.Sources)
        {
            var relation = (source.Target as RelationTarget)?.Relation;
            if (relation is DerivedTable derived)
                Query(derived.Query);
            else if (relation is ValuesTable values)
                Expressions(values.Rows, [.. values.Syntax.RowValues]);
            else if (relation is TableFunctionCall call)
                Expressions(call.Arguments, [.. call.Syntax.Parameters]);
        }
    }

    /// <summary>The conditions of the joins in a FROM.</summary>
    private void Joins(TableReference reference, QueryScope bound)
    {
        switch (reference)
        {
            case QualifiedJoin join:
                Joins(join.FirstTableReference, bound);
                Joins(join.SecondTableReference, bound);
                Expressions(bound, join.SearchCondition);
                break;
            case UnqualifiedJoin join:
                Joins(join.FirstTableReference, bound);
                Joins(join.SecondTableReference, bound);
                break;
            case JoinParenthesisTableReference parenthesis:
                Joins(parenthesis.Join, bound);
                break;
        }
    }

    // ---- expressions -------------------------------------------------------------------------------------------------------

    private void Expressions(NameEnvironment names, params ReadOnlySpan<TSqlFragment?> nodes) => Expressions(QueryScope.Empty(null, names), nodes);

    private void Expressions(QueryScope bound, params ReadOnlySpan<TSqlFragment?> nodes)
    {
        var visitor = new Nodes(this, new CreateScope(bound, binder, types, null));
        foreach (var node in nodes)
            node?.Accept(visitor);
    }

    private BoundQuery Bind(QueryExpression query, QueryScope around) => binder.Bind(query, around, around.Names);

    private void Check(TSqlFragment node, CreateScope scope)
    {
        foreach (var check in checks)
            check.Check(node, scope, found);
    }

    /// <summary>Gives the checks each node in one scope; a subquery is bound in a scope of its own, inside this one.</summary>
    private sealed class Nodes(ExpressionsAtCreate pass, CreateScope scope) : TSqlFragmentVisitor
    {
        public override void Visit(TSqlFragment fragment) => pass.Check(fragment, scope);

        public override void ExplicitVisit(ScalarSubquery node)
        {
            if (node?.QueryExpression is { } query)
                pass.Query(pass.Bind(query, scope.Bound));
        }
    }
}
