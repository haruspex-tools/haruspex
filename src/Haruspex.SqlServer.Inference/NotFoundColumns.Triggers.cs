using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The bodies of the triggers a walked statement fires. No walk follows one, since nothing it does types a result, so its names are
// bound here, statement by statement: all of them, since the server binds the whole text at CREATE, reached or not.
internal sealed partial class NotFoundColumns
{
    private readonly List<(SourceSpan Span, Trigger? Dml, StatementList Body)> fired = [];

    /// <summary>The bodies already read, and the views and functions read because a trigger names them.</summary>
    private readonly HashSet<object> read = new(ReferenceEqualityComparer.Instance);

    /// <summary>Notes a DML trigger that a statement walked may fire, whose body is then checked.</summary>
    /// <param name="trigger">The trigger.</param>
    public void Fired(Trigger trigger) => Fired(trigger.Span, trigger, trigger.Body);

    /// <summary>Notes a DDL trigger on the database that a statement walked may fire, whose body is then checked.</summary>
    /// <param name="trigger">The trigger.</param>
    public void Fired(DdlTrigger trigger) => Fired(trigger.Span, null, trigger.Body);

    private void Fired(SourceSpan span, Trigger? dml, ModuleBody body)
    {
        if (body is SqlBody { Statements: { } statements } && read.Add(statements))
            fired.Add((span, dml, statements));
    }

    /// <summary>Checks the body of each trigger noted, and the views and inline functions it names, which nothing else may have read.</summary>
    private void Triggers()
    {
        foreach (var (span, dml, body) in fired)
        {
            var binder = bindings.For(span, dml is null ? DatabaseTriggers : SchemaSearch.Within(dml));
            var names = NameEnvironment.Empty.WithDeclarations(binder.Declarations([], body));
            if (dml is not null)
                names = binder.WithChangedRows(dml, names);
            body.Accept(new Statements(this, model.Names, binder, names));
            if (dml is not null)
            {
                if (names.Find("inserted", model.Names) is PseudoTable { Columns: not null } rows)
                    body.Accept(new Updated(this, model.Names, dml, rows));
                Readable(model.FindReadable(dml.Parent));
            }

            Named(body, dml?.Name.Schema ?? DatabaseTriggers.Own);
        }

        fired.Clear();
    }

    /// <summary>Checks the views and inline functions a fragment names, and those they name.</summary>
    private void Named(TSqlFragment fragment, string? schema)
    {
        foreach (var name in StatementNames.InBindingOrder(fragment, model, schema))
            Readable(name.Found);
    }

    private void Readable(SchemaObject? named)
    {
        var (query, parameters) = named switch
        {
            View { Redefinition: null, Query: { } own } => (own, (IReadOnlyList<Parameter>)[]),
            InlineFunction { Redefinition: null } inline => (inline.Query, inline.Parameters),
            _ => (null, []),
        };
        if (named is not Module module || query is null || !read.Add(module))
            return;
        var binder = bindings.For(module.Span, SchemaSearch.Within(module));
        query.Accept(new Statements(this, model.Names, binder, NameEnvironment.Empty.WithDeclarations(binder.Declarations(parameters))));
        Named(query, module.Name.Schema);
    }

    /// <summary>
    /// Binds the columns each statement names, in its queries and in the expressions of <c>SET</c>, <c>DECLARE</c>, <c>IF</c> and
    /// <c>WHILE</c>, at any depth. A temporary table's columns aren't known to it, so nothing is found over one.
    /// </summary>
    private sealed class Statements(NotFoundColumns columns, NameComparison collation, Binder binder, NameEnvironment names) : TSqlFragmentVisitor
    {
        public override void Visit(SelectStatement node) =>
            With(node, inForce => columns.Query(node.QueryExpression, null, inForce, binder));

        public override void Visit(InsertStatement node) => With(node, inForce =>
        {
            switch (node.InsertSpecification.InsertSource)
            {
                case SelectInsertSource { Select: var query }:
                    columns.Query(query, null, inForce, binder);
                    break;
                case ValuesInsertSource { RowValues: var rows }:
                    foreach (var row in rows)
                        Alone(row, inForce);
                    break;
            }
        });

        public override void Visit(UpdateStatement node) => With(node, inForce => columns.Update(node.UpdateSpecification, inForce, binder));

        public override void Visit(DeleteStatement node) => With(node, inForce => columns.Delete(node.DeleteSpecification, inForce, binder));

        public override void Visit(IfStatement node) => Alone(node.Predicate, names);

        public override void Visit(WhileStatement node) => Alone(node.Predicate, names);

        public override void Visit(SetVariableStatement node) => Alone(node.Expression, names);

        public override void Visit(DeclareVariableElement node) => Alone(node.Value, names);

        /// <summary>Binds an expression that reads no source of its statement's.</summary>
        private void Alone(TSqlFragment? expression, NameEnvironment inForce) => expression?.Accept(new Checker(columns, binder, QueryScope.Empty(null, inForce)));

        /// <summary>Reads a statement with its CTEs in force, after their own queries. One that names a CTE twice is refused for that (239).</summary>
        private void With(StatementWithCtesAndXmlNamespaces statement, Action<NameEnvironment> body)
        {
            var with = statement.WithCtesAndXmlNamespaces;
            if (CommonTables.Repeated(with, collation) is not null)
                return;
            var bound = columns.WithCtes(with, names, binder);
            foreach (var cte in bound.Ctes)
                columns.Each(cte.Query, binder);
            body(bound.Names);
        }
    }

    /// <summary>Finds each <c>UPDATE(column)</c> of a trigger whose table or view has no such column, which the server refuses as it does a query's.</summary>
    private sealed class Updated(NotFoundColumns columns, NameComparison collation, Trigger trigger, PseudoTable rows) : TSqlFragmentVisitor
    {
        public override void Visit(UpdateCall node)
        {
            var name = node.Identifier.Value;
            if (rows.Columns is not { } known || known.Any(c => collation.Compare(c, name) != NameMatch.Different))
                return;
            var at = trigger.Span.At(node.Identifier);
            var problem = new BindingProblem(BindingProblemKind.UnresolvedColumn, $"The {(rows.Written is null ? "view" : "table")} {trigger.Parent} has no column {name}.", at);
            columns.found.TryAdd((at, null), new Found(new MissingColumn(problem) { Refusal = 207 }, name, null, null));
        }
    }
}
