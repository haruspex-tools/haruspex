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
/// <param name="stored">The columns a write stores its values in.</param>
/// <param name="conversions">The check that is also given what each write pairs with a column, and what rows and queries combine.</param>
/// <param name="compared">The check that is also given each query, and how a set operation is sorted, for what it compares.</param>
/// <param name="operations">What a set operation is refused for, once its queries are bound.</param>
/// <param name="clauses">The check that is given each clause of a statement as a whole.</param>
/// <param name="groups">The check that is given each query and set operation, for which columns it reads.</param>
/// <param name="documents">The check that is given each query, for the document a <c>FOR XML</c> writes from it.</param>
/// <param name="collations">The check that is given each expression, set operation and <c>VALUES</c> list, for the collations that meet in it.</param>
/// <param name="reads">What notes the columns read, for the checks of a whole clause.</param>
/// <param name="collation">How the database compares names.</param>
/// <param name="tables">What refuses a table for more than its expressions.</param>
/// <param name="rowsets">What refuses a rowset function for its arguments.</param>
/// <param name="methods">What finds the calls of XML's methods that the server surely takes.</param>
/// <param name="faults">What refuses a call of one of XML's methods, for how it is written and where it stands.</param>
/// <param name="checks">The other checks.</param>
internal sealed class ExpressionsAtCreate(OperandTypes types, Binder binder, WrittenColumns stored, ConversionRefusals conversions, ComparedRefusals compared, SetOperationRefusals operations, ClauseRefusals clauses, GroupRefusals groups, DocumentRefusals documents, CollationRefusals collations, ColumnReads reads, NameComparison collation, DefinitionRefusals tables, RowsetRefusals rowsets, XmlMethodReads methods, XmlMethodRefusals faults, IReadOnlyList<ICreateCheck> checks)
{
    private readonly List<PlacedRefusal> found = [];
    private readonly HashSet<TSqlFragment> unread = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSqlFragment> skipped = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TSqlFragment> outputs = new(ReferenceEqualityComparer.Instance);

    /// <summary>What is written as a column and isn't read as one: the kind <c>ISJSON</c> tests for, and what a <c>SET</c> writes.</summary>
    private readonly HashSet<TSqlFragment> unreadNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The joins whose conditions are gone through, the innermost first: the scope of each one's FROM, and as the join reads it.</summary>
    private readonly Stack<(QueryScope From, QueryScope Joined)> joining = [];

    /// <summary>
    /// What is there but can't be read where it is gone through, which is refused by a check of its own: the query whose <c>TOP</c> or <c>OFFSET</c> it is (4115, <see cref="ClauseRefusals"/>), or both tables of
    /// the <c>MERGE</c> whose action it is (4104). Null elsewhere.
    /// </summary>
    private QueryScope? counted;

    /// <summary>The rowset functions of a view's or an inline function's query that the level lacks (208).</summary>
    private IReadOnlyList<PlacedRefusal> lacking = [];

    /// <summary>
    /// The clauses of the <c>SET</c>s and the <c>OUTPUT INTO</c>s gone through that the server may not read, since their write is through what may not take it
    /// (<see cref="WrittenColumns.Reads"/>).
    /// </summary>
    public IReadOnlySet<TSqlFragment> Unread => unread;

    /// <summary>
    /// The clauses of <see cref="Unread"/>'s <c>SET</c>s whose target is surely known (<see cref="WrittenColumns.IsOfTheProject"/>). Through any other, a derived
    /// table or document the server refuses may still refuse the module or fail the call, so its results aren't claimed.
    /// </summary>
    public IReadOnlySet<TSqlFragment> Skipped => skipped;

    /// <summary>The <c>OUTPUT</c>s, without <c>INTO</c>, that the server may not read, as it may not those of <see cref="Unread"/>.</summary>
    public IReadOnlySet<TSqlFragment> UnreadOutputs => outputs;

    /// <summary>The calls of XML's methods gone through that the server surely takes.</summary>
    public IReadOnlySet<TSqlFragment> Methods => methods.Found;

    /// <summary>What the checks find in a view's or inline function's query.</summary>
    /// <param name="select">The query.</param>
    /// <param name="names">Its parameters, or nothing.</param>
    /// <param name="notFound">The rowset functions in it that the level lacks, each refused where it stands.</param>
    public IReadOnlyList<PlacedRefusal> Of(SelectStatement select, NameEnvironment names, IReadOnlyList<PlacedRefusal> notFound)
    {
        lacking = notFound;
        documents.Read(select);
        Statement(select, names);
        return Ordered();
    }

    /// <summary>What the checks find in the table a function returns, which the server makes after it has looked at the parameters' defaults.</summary>
    /// <param name="returned">The table.</param>
    /// <param name="parameters">The function's parameters.</param>
    public IReadOnlyList<PlacedRefusal> Of(DeclaredTable returned, IReadOnlyList<Parameter> parameters)
    {
        var after = parameters.Select(p => p.Default is { } value ? value.StartOffset + value.FragmentLength : 0).DefaultIfEmpty(0).Max();
        Definition(returned, new StatementList(), after);
        return Ordered();
    }

    /// <summary>What the checks find in a table's computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s.</summary>
    /// <param name="table">A table, or the one a function returns.</param>
    public IReadOnlyList<PlacedRefusal> Of(ITable table)
    {
        Definition(table, new StatementList(), 0);
        return Ordered();
    }

    /// <summary>What the checks find in a body's statements.</summary>
    /// <param name="statements">The statements.</param>
    /// <param name="names">Its declarations, and a trigger's <c>inserted</c> and <c>deleted</c>.</param>
    /// <param name="own">Whether a statement's own document is checked too, as in a query file.</param>
    public IReadOnlyList<PlacedRefusal> Of(StatementList statements, NameEnvironment names, bool own = false)
    {
        ArgumentNullException.ThrowIfNull(statements);
        documents.Read(statements, own);
        foreach (var statement in statements.Statements)
            Statement(statement, names);
        return Ordered();
    }

    /// <summary>What the parameters' defaults are refused for, which the server looks at before the body.</summary>
    /// <param name="parameters">The module's parameters.</param>
    public IReadOnlyList<PlacedRefusal> Of(IReadOnlyList<Parameter> parameters)
    {
        var refused = new List<PlacedRefusal>();
        conversions.Defaults(parameters, refused);
        return refused;
    }

    /// <summary>What was found, an inner expression before one around it that ends where it does.</summary>
    private List<PlacedRefusal> Ordered() => [.. InOrder(found)];

    private static IOrderedEnumerable<PlacedRefusal> InOrder(IEnumerable<PlacedRefusal> refusals) => refusals.OrderBy(f => f.Offset).ThenByDescending(f => f.At.StartOffset);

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
                    Definition(declared, declare, declare.StartOffset);
                break;
            case PrintStatement or ReturnStatement:
                Expressions(names, statement);
                if (statement is PrintStatement print)
                    faults.Printed(print, At(QueryScope.Empty(null, names)), found);
                break;
            case SelectStatement { QueryExpression: { } query } select:
                var whole = binder.Bind(query, null, With(select.WithCtesAndXmlNamespaces, names));
                Query(whole, own: true);
                collations.Sent(whole, found);
                clauses.Into(select, whole, found);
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
            Query(cte.Query, uncombined: cte.Symbol.IsRecursive);
        return bound.Names;
    }

    /// <summary>
    /// The first refusal of a table's definition (<see cref="RefusedTable"/>), whose expressions are read over the table's own row: the server checks its
    /// computed columns before the rest (observed: <c>RefusedOperatorObservationTests</c>).
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="at">Its declaration; for one that isn't in a body, a fragment that is nowhere in it.</param>
    /// <param name="offset">Where it is checked for what its expressions don't say.</param>
    private void Definition(ITable table, TSqlFragment at, int offset)
    {
        SourceTarget? target = table switch
        {
            Table permanent => new TableTarget(permanent),
            TableType type => new RelationTarget(new TableVariable(type.As("@type"))),
            DeclaredTable declared => new RelationTarget(new TableVariable(declared)),
            _ => null,
        };
        if (target is null)
            return;
        var row = QueryScope.OfRow(new BoundSource(null, target, null, new NamedTableReference()), NameEnvironment.Empty);
        var before = found.ToList();
        found.Clear();
        Expressions(row, [.. table.Columns.Select(c => c.ComputedExpression)]);
        ClrValues(table, row, at, found.Exists(f => !f.Unsaid) ? null : offset, table.Columns.Select(c => c.ComputedExpression));
        var ofComputed = found.Exists(f => !f.Unsaid);
        var isUnsure = !ofComputed && found.Count > 0;
        if (!ofComputed)
        {
            // A body's own table has its columns' defaults on them, and a table of the schema has them beside.
            List<ColumnDefault> defaults = [.. (table as Table)?.Defaults ?? (table as TableType)?.Defaults ?? []];
            foreach (var column in table.Columns)
            {
                if (column.Default is { } value)
                    defaults.Add(new ColumnDefault(column.Name, value));
            }

            Expressions(row, [.. defaults.Select(d => d.Expression), .. table.Checks.Select(c => c.Expression)]);
            ClrValues(table, row, at, null, [.. defaults.Select(d => d.Expression), .. table.Checks.Select(c => c.Expression)]);
            foreach (var (_, value) in defaults.Where(d => IsClr(table, table.Column(d.Column))))
                found.Add(PlacedRefusal.MayBe(at, value.StartOffset));
            foreach (var (name, value) in defaults)
                conversions.Default(table.Column(name), table, value, At(row), found);
        }

        // A place where the server may refuse the table is no refusal of it: one before what does refuse it hedges that, a computed column being before every default and check, and one in a body hedges what comes after a table nothing here refuses.
        var unsaid = found.Where(f => f.Unsaid).ToList();
        found.RemoveAll(f => f.Unsaid);
        var first = Ordered().FirstOrDefault();
        var refused = found.Select(f => f.At.StartOffset).ToList();
        found.Clear();
        found.AddRange(before);
        if (tables.First(table, at is DeclareTableVariableStatement, first, ofComputed, refused) is { } why)
        {
            var said = isUnsure || unsaid.Exists(u => first is null || u.Offset < first.Offset) ? why.AfterAnother() : why;
            found.Add(first is not null && why.Why == first.Why.Why ? first with { Why = said } : new PlacedRefusal(at, offset, said));
        }
        else if (unsaid.Count > 0 && table is DeclaredTable)
        {
            found.Add(PlacedRefusal.MayBe(at, offset));
        }
    }

    /// <summary>
    /// Notes each expression of a table's that has a value of a CLR type in it, and each <c>DEFAULT</c> of such a column. The server refuses it (2785) in a table type, a table variable and the table a
    /// function returns, whatever the expression does, and that isn't said. A table of the schema takes it (observed: <c>ClrValueObservationTests.A_table_without_a_name_in_the_schema_takes_no_clr_value</c>).
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="row">Its columns.</param>
    /// <param name="at">Its declaration.</param>
    /// <param name="offset">Where the server refuses it; null for where each expression stands.</param>
    /// <param name="expressions">The expressions.</param>
    private void ClrValues(ITable table, QueryScope row, TSqlFragment at, int? offset, IEnumerable<TSqlFragment?> expressions)
    {
        if (table is Table)
            return;
        foreach (var expression in expressions.OfType<TSqlFragment>())
        {
            var values = new Values();
            expression.Accept(values);
            if (values.Found.Exists(v => v is FunctionCall { CallTarget: UserDefinedTypeCallTarget } or UserDefinedTypePropertyAccess || types.Of(v, row, binder) is { Type.Family: TypeFamily.Clr }
                || ((v as ColumnReferenceExpression ?? (v is FunctionCall call ? ClrMethodReads.Column(call) : null)) is { } column && binder.Resolve(column, row) is RelationColumn { Ordinal: >= 0 and var own } && IsClr(table, table.Columns.ElementAtOrDefault(own)))))
            {
                found.Add(PlacedRefusal.MayBe(at, offset ?? expression.StartOffset));
            }
        }
    }

    /// <summary>Whether a column of a table that isn't the schema's is of a CLR type, the system's or the project's own.</summary>
    private bool IsClr(ITable table, Column? column) => table is not Table && (types.Of(table, column) is { Type.Family: TypeFamily.Clr } || types.IsOwnClr(column?.Type));

    private void Insert(InsertSpecification insert, NameEnvironment names)
    {
        Top(insert.TopRowFilter, QueryScope.Empty(null, names), null);
        var written = stored.Of(insert.Target, null, insert.Columns, names, binder);
        switch (insert.InsertSource)
        {
            case SelectInsertSource { Select: { } query } source:
                var bound = binder.Bind(query, null, names);
                Query(bound, own: true);
                conversions.Stored(source, types.Given(bound, binder), written, insert.Columns, "the INSERT's value", insert, found);
                break;
            case ValuesInsertSource { RowValues: { Count: > 0 } rows } source:
                var row = QueryScope.Empty(null, names);
                foreach (var values in rows)
                    collations.Enter(row, values);
                Expressions(row, [.. rows]);
                conversions.Stored(source, Rows(source, rows, QueryScope.Empty(null, names)), written, insert.Columns, "the INSERT's value", insert, found);
                break;
        }

        Output(insert, null, null, names);
    }

    private void Update(UpdateSpecification update, NameEnvironment names)
    {
        var bound = binder.BindUpdate(update, names).Scope;
        From(update.FromClause, bound);
        collations.Enter(bound, update.WhereClause);
        Expressions(bound, update.WhereClause);
        Top(update.TopRowFilter, QueryScope.Empty(null, names), null);
        if (stored.Reads(update, update.FromClause, names, binder))
        {
            Assignments(update.SetClauses, bound, update.Target, update.FromClause, update);
        }
        else
        {
            unread.UnionWith(update.SetClauses);
            if (stored.IsOfTheProject(update, names, binder))
                skipped.UnionWith(update.SetClauses);
        }

        Output(update, update.FromClause, update.WhereClause?.SearchCondition, names);
    }

    private void Delete(DeleteSpecification delete, NameEnvironment names)
    {
        var from = delete.FromClause ?? new FromClause { TableReferences = { delete.Target } };
        if (binder.Bind(new QuerySpecification { FromClause = from }, null, names) is BoundSpecification { Scope: var bound })
        {
            From(from, bound);
            collations.Enter(bound, delete.WhereClause);
            Expressions(bound, delete.WhereClause);
        }

        Top(delete.TopRowFilter, QueryScope.Empty(null, names), null);

        Output(delete, delete.FromClause, delete.WhereClause?.SearchCondition, names);
    }

    private void Merge(MergeSpecification merge, NameEnvironment names)
    {
        var bound = binder.BindMerge(merge, names).Scope;
        Sources(bound);
        Joins(merge.TableReference, bound);
        Expressions(bound, merge.SearchCondition);
        Top(merge.TopRowFilter, QueryScope.Empty(null, names), null);

        // Through another source, a MERGE whose actions write two tables or name a column twice is refused for that, so nothing is said of the values it stores.
        var known = binder.WrittenTable(merge.Target, null, names) is not null || stored.OfMerge(merge, names, binder) is not null;
        var hidden = new List<(MergeActionClause Clause, TSqlFragment Read, ColumnReferenceExpression? Column, bool InDoubt, bool HasOther)>();
        foreach (var clause in merge.ActionClauses)
        {
            collations.Enter(bound, clause.SearchCondition);
            Expressions(bound, clause.SearchCondition);

            // A condition that reads the table with no row there is refused before anything a WHEN writes (5333, 5334), of which nothing is said.
            if (clause.SearchCondition is { } condition && binder.HiddenIn(merge, clause.Condition, condition, names) is not (null, false))
                found.Add(PlacedRefusal.MayBe(condition, condition.StartOffset));
            var seen = binder.MergeScope(merge, clause.Condition, names);
            var before = found.Count;
            var outer = counted;
            counted = bound;
            switch (clause.Action)
            {
                case UpdateMergeAction { SetClauses: { Count: > 0 } sets }:
                    Assignments(sets, seen, merge.Target, null, merge, known);
                    Keep(clause, sets[0], [.. sets.OfType<AssignmentSetClause>().Select(s => s.NewValue)], before);
                    break;
                case InsertMergeAction { Source: { RowValues: { Count: > 0 } rows } values } insert:
                    Expressions(seen, [.. rows]);
                    var into = known ? stored.Of(merge.Target, null, insert.Columns, names, binder) : null;
                    conversions.Stored(values, Rows(values, rows, seen), into, insert.Columns, "the MERGE's value", merge, found);

                    // Another number of values than of columns is refused before what they read (109, 110, 213).
                    if (rows.Any(r => r.ColumnValues.Count != (insert.Columns.Count > 0 ? insert.Columns.Count : into?.Count)))
                        found.Add(PlacedRefusal.MayBe(values, values.StartOffset));
                    Keep(clause, values, [.. rows], before);
                    break;
            }

            counted = outer;
        }

        Refused();
        Output(merge, null, null, names);

        // Keeps what the values read of the table with no row there, and whether they are refused for more than what they store.
        void Keep(MergeActionClause clause, TSqlFragment at, IReadOnlyList<TSqlFragment?> values, int before)
        {
            var hasOther = found.Skip(before).Any(f => f.StoredBy is null);
            var read = values.OfType<TSqlFragment>().Select(v => binder.HiddenIn(merge, clause.Condition, v, names)).ToList();
            var inDoubt = read.Any(r => r.InDoubt);
            if (inDoubt)
                found.Add(PlacedRefusal.MayBe(at, at.StartOffset));
            hidden.Add((clause, at, read.Select(r => r.Hidden).FirstOrDefault(c => c is not null), inDoubt, hasOther));
        }

        // Which of such a name and another error of any action's values the server gives first goes by the columns the actions write (observed: MergeReadObservationTests), and isn't worked out. So
        // beside one there is a doubt, before what any action writes and after a column that is set twice. What a column can't store comes after such a name.
        void Refused()
        {
            if (DmlTarget.Of(merge.Target, null, null, collation).Direct is { IsTemporary: true })
                return;
            if (hidden.Any(h => h.Column is not null || h.InDoubt) && hidden.Any(h => h.HasOther))
                found.Add(PlacedRefusal.MayBe(merge.ActionClauses[^1].Action, merge.StartOffset + merge.FragmentLength));
            foreach (var (clause, at, column, _, _) in hidden)
            {
                if (column is null)
                    continue;
                var ofInsert = clause.Action is InsertMergeAction;
                var why = ofInsert
                    ? new ModuleRefusal($"the MERGE's INSERT reads {Typer.Text(column)}, a column of its target, which has no row there, and SQL Server refuses it (error 4104)", "read a column of the source")
                    : new ModuleRefusal($"the MERGE's WHEN NOT MATCHED BY SOURCE reads {Typer.Text(column)}, a column of its source, which has no row there, and SQL Server refuses it (error 4104)", "read a column of the target");
                found.Add(ofInsert ? new PlacedRefusal(at, 0, why) { StoredBy = merge } : new PlacedRefusal(at, at.StartOffset, why));
            }
        }
    }

    private void Assignments(IList<SetClause> clauses, QueryScope bound, TableReference target, FromClause? from, DataModificationSpecification write, bool followed = true)
    {
        var known = DmlTarget.KnownAs(write, collation);

        // Each column by itself: a SET of columns that together can't be written (4405) is read all the same in a MERGE.
        var scope = new CreateScope(bound, binder, types, column => stored.Of(target, from, [column], bound.Names, binder, known) is [var into] ? into : null);
        var visitor = new Nodes(this, scope);
        foreach (var clause in clauses)
        {
            collations.Enter(bound, clause);
            clause.Accept(visitor);
            if (clause is AssignmentSetClause set)
                conversions.Variable(set, scope, write as MergeSpecification, found);
        }

        if (followed)
            conversions.Stored(clauses, stored.Of(target, from, [.. ConversionRefusals.Setting(clauses).Select(c => c.Column)], bound.Names, binder, known), scope, write, found);
    }

    /// <summary>
    /// The types an INSERT's rows give together, whose columns are combined first; null where the rows aren't of one length. <c>DEFAULT</c> counts as
    /// NULL does: it is of any type (observed: <c>RefusedConversionObservationTests</c>).
    /// </summary>
    private IReadOnlyList<OperandType?>? Rows(TSqlFragment source, IList<RowValue> rows, QueryScope bound)
    {
        var given = Rows(rows, bound);
        conversions.Meeting(source, source.StartOffset + source.FragmentLength, given, "VALUES", found);
        return given.All(r => r.Count == given[0].Count) ? [.. given[0].Select((_, i) => OperandTypes.Together([.. given.Select(r => r[i])]))] : null;
    }

    private List<IReadOnlyList<OperandType?>> Rows(IList<RowValue> rows, QueryScope bound) =>
        [.. rows.Select(r => (IReadOnlyList<OperandType?>)[.. r.ColumnValues.Select(v => v is DefaultLiteral ? OperandType.Null : types.Of(v, bound, binder))])];

    /// <summary>A write's <c>OUTPUT</c>, whose <c>inserted</c> and <c>deleted</c> have the target's columns where it is one table.</summary>
    private void Output(DataModificationSpecification write, FromClause? from, BooleanExpression? where, NameEnvironment names)
    {
        if (write.OutputClause is null && write.OutputIntoClause is null)
            return;
        if (!stored.Reads(write, from, names, binder))
        {
            if (write.OutputIntoClause is { } unheeded)
                unread.Add(unheeded);
            if (write.OutputClause is { } output)
                outputs.Add(output);
            return;
        }

        var written = binder.WrittenTable(write.Target, from, names);
        Collections.EquatableArray<string>? columns = written is null ? null : [.. written.Columns.Select(c => c.Name)];
        foreach (var (clause, list) in new (TSqlFragment?, IList<SelectElement>?)[] { (write.OutputClause, write.OutputClause?.SelectColumns), (write.OutputIntoClause, write.OutputIntoClause?.SelectColumns) })
        {
            if (clause is not null && list is not null)
            {
                var query = binder.BindOutput(write, clause, list, from, where, names, columns, columns, written).Query;
                Expressions(query.Scope, [.. list]);
                if (clause is OutputIntoClause into)
                    conversions.Stored(into, types.Given(query, binder), stored.OfOutput(into, names, binder), into.IntoTableColumns, "the OUTPUT's value", null, found);
            }
        }
    }

    // ---- queries -----------------------------------------------------------------------------------------------------------

    /// <summary>What a query holds, then what its set operations combine.</summary>
    /// <param name="query">The query.</param>
    /// <param name="chain">The outermost operation of the chain of queries, combined at once, that it is part of; null where it isn't in one (<see cref="QueryChain"/>).</param>
    /// <param name="uncombined">Whether nothing is said of what is combined: in a recursive CTE, whose queries must be of one type already (240), and where the server groups the operations otherwise (<see cref="QueryChain.Regrouped"/>).</param>
    /// <param name="exists">Whether it is all an <c>EXISTS</c> has.</param>
    /// <param name="own">Whether it is a statement's own query, whose set operation may be sorted only by a column, and whose <c>FOR</c> clause is the whole's.</param>
    /// <param name="inside">Whether it is an <c>INTERSECT</c> or an <c>EXCEPT</c> inside another (<see cref="QueryChain.IsInside"/>).</param>
    private void Query(BoundQuery query, BoundSetOperation? chain = null, bool uncombined = false, bool exists = false, bool own = false, bool inside = false)
    {
        switch (query)
        {
            case BoundSetOperation set:
                uncombined |= QueryChain.Regrouped(set);
                Combined(set, set.First, chain, uncombined);
                var ofFirst = found.Count;
                Combined(set, set.Second, chain, uncombined);
                if (!uncombined && found.Count > ofFirst && operations.MayBeRefused(set, set.First) is { } first)
                    found.Insert(ofFirst, PlacedRefusal.MayBe(first.Operation, ClauseRefusals.Combined(first)));
                if (chain is null)
                    groups.Widths(set, own, found);

                // The collations of a chain's columns come before their types, but for some columns before them (observed: RefusedCollationObservationTests, SetOperationOrderObservationTests).
                if (chain is null && !uncombined)
                {
                    List<PlacedRefusal> met = [];
                    var before = found.Count;
                    var isAfter = collations.Operation(set, met) is { } column ? operations.ComesBefore(set, column) : false;
                    if (isAfter == true)
                        operations.Operation(set, inside, found);
                    if (isAfter is null)
                        found.Add(PlacedRefusal.MayBe(set.Operation, ClauseRefusals.Combined(set)));
                    found.AddRange(met);
                    if (isAfter != true)
                        operations.Operation(set, inside, found);
                    if (found.Count > before && (operations.MayBeRefused(set, set.First) ?? operations.MayBeRefused(set, set.Second)) is not null)
                        found.Insert(before, PlacedRefusal.MayBe(set.Operation, ClauseRefusals.Combined(set)));
                }

                Sorted(set, uncombined, own);
                break;
            case BoundParenthesis parenthesis:
                Query(parenthesis.Inner, chain, uncombined, exists, own, inside);
                break;
            case BoundSpecification { Query: var specification, Scope: var bound } whole:
                foreach (var item in specification.OrderByClause?.OrderByElements ?? [])
                    clauses.Sorted(item, whole, combined: false, found);
                collations.Enter(whole);
                compared.Query(whole, exists, found);
                From(specification.FromClause, bound);
                faults.Grouped(specification.GroupByClause);
                foreach (var star in specification.SelectElements.OfType<SelectStarExpression>())
                    methods.Read(star, bound);
                Expressions(
                    bound,
                    [
                        specification.WhereClause, specification.GroupByClause, specification.HavingClause, specification.WindowClause,
                        .. specification.SelectElements,

                        // A name of the select list is that column, before any source's.
                        .. (specification.OrderByClause?.OrderByElements ?? []).Where(e => !StatementNames.NamesSelectListColumn(specification, e.Expression, collation)),
                    ]);
                groups.Query(whole, exists, faults.Paths, found);
                collations.Distinct(whole, found);
                var around = QueryScope.Empty(bound.Parent, bound.Names);
                Top(specification.TopRowFilter, around, bound);
                Offset(specification.OffsetClause, around, bound);
                break;
        }

        documents.Query(query, found);
    }

    /// <summary>What one of the two queries of a set operation holds.</summary>
    private void Combined(BoundSetOperation set, BoundQuery one, BoundSetOperation? chain, bool uncombined) =>
        Query(one, QueryChain.Continues(set, one) is null ? null : chain ?? set, uncombined, inside: QueryChain.IsInside(set, one));

    /// <summary>What a set operation's own <c>ORDER BY</c> and <c>OFFSET</c> hold, once its columns are combined.</summary>
    private void Sorted(BoundSetOperation set, bool uncombined, bool own)
    {
        if (BoundQueries.Of(set).First() is not BoundSpecification first)
            return;
        foreach (var item in set.Operation.OrderByClause?.OrderByElements ?? [])
        {
            clauses.Sorted(item, first, combined: true, found);
            if (own && !StatementNames.NamesSelectListColumn(first.Query, item.Expression, collation))
            {
                Expressions(first.Scope, item);
                groups.Sorted(item, set, found);
            }
        }

        if (!uncombined)
            compared.Sorted(set, found);
        Offset(set.Operation.OffsetClause, QueryScope.Empty(first.Scope.Parent, first.Scope.Names), null);
    }

    /// <summary>A <c>TOP</c>, which is read outside its query: a name in it is one of the query around it, if any (observed: <c>RefusedClauseObservationTests</c>).</summary>
    private void Top(TopRowFilter? top, QueryScope around, QueryScope? own)
    {
        if (top is null)
            return;
        var outer = counted;
        counted = own;
        Expressions(around, top.Expression);
        counted = outer;
        if (clauses.Top(top, around, own, found))
            conversions.Percentage(top, types.Of(top.Expression, around, binder), found);
    }

    /// <summary>An <c>OFFSET</c> and its <c>FETCH</c>, read as a <c>TOP</c> is.</summary>
    private void Offset(OffsetClause? offset, QueryScope around, QueryScope? own)
    {
        if (offset is null)
            return;
        var outer = counted;
        counted = own;
        Expressions(around, offset.OffsetExpression, offset.FetchExpression);
        counted = outer;
        clauses.Offset(offset, around, own, found);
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
            if (relation is XmlNodesCall nodes)
            {
                methods.Read(nodes);
                if (faults.Check(nodes, At(nodes.Arguments), found))
                    Expressions(nodes.Arguments, [.. nodes.Path]);
            }

            if (relation is DerivedTable derived)
            {
                Query(derived.Query);
            }
            else if (relation is ValuesTable { Syntax: { RowValues: [.., var last] rows } syntax } values)
            {
                Expressions(values.Rows, [.. rows]);
                conversions.Meeting(syntax, last.StartOffset + last.FragmentLength, Rows(rows, values.Rows), "VALUES", found);
                collations.Rows(values, found);
            }
            else if (relation is TableFunctionCall call)
            {
                Expressions(call.Arguments, [.. call.Syntax.Parameters]);
                if (call.Callee is KnownCallee { Function: { Redefinition: null } function })
                    conversions.Arguments(call.Syntax, function, call.Syntax.Parameters, At(call.Arguments), found);
            }
            else if (rowsets.Of(relation) is { } rowset)
            {
                Expressions(rowset.Scope, [.. rowset.Arguments]);
                RowsetRefusals.Check(rowset, At(rowset.Scope), found);
            }
            else if (rowsets.Unread(relation) is { } unread)
            {
                found.Add(PlacedRefusal.MayBe(unread));
            }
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
                collations.Enter(bound, join.SearchCondition);

                // Its condition reads no source but its own: one further on isn't joined yet (4104), and a name that one has too isn't of two (209).
                joining.Push((bound, bound.Under(join)));
                Expressions(bound, join.SearchCondition);
                joining.Pop();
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
        var visitor = new Nodes(this, At(bound));
        foreach (var node in nodes)
            node?.Accept(visitor);
    }

    private bool IsOfOneColumn(BoundQuery query) => types.Given(query, binder) is { Count: 1 };

    private BoundQuery Bind(QueryExpression query, QueryScope around) => binder.Bind(query, around, around.Names);

    private void Check(TSqlFragment node, CreateScope scope)
    {
        reads.Check(node, scope, found);
        if (node is FunctionCall call)
            faults.Check(call, scope, found);
        if (node is ColumnReferenceExpression column)
        {
            methods.Read(column, scope.Bound);
            NotFound(column, scope.Bound);
        }

        if (node is AssignmentSetClause { Column: { } written })
            unreadNames.Add(written);
        if (node is FunctionCall { Parameters: [_, ColumnReferenceExpression kind] } test && Typer.TypingOf(test)?.Function == ScalarFunctions.IsJson)
            unreadNames.Add(kind);

        // The checks of a node's own types first: CHOOSE's index is refused before its values are (observed: RefusedExpressionObservationTests).
        foreach (var check in checks)
            check.Check(node, scope, found);
        conversions.Check(node, scope, found);
        compared.Check(node, scope, found);
        collations.Check(node, scope.Bound, found);
    }

    /// <summary>
    /// Notes a column the server doesn't find where it is read: of no source, of more than one (209), or of one named before it is joined (4104). That goes unsaid here, and what follows it isn't surely
    /// the first error (observed: <c>UnsaidErrorOrderObservationTests</c>).
    /// </summary>
    private void NotFound(ColumnReferenceExpression column, QueryScope bound)
    {
        if (column.ColumnType != ColumnType.Regular || unreadNames.Contains(column))
            return;
        var to = binder.Resolve(column, joining.Aggregate(bound, (scope, join) => scope.With(join.From, join.Joined)));
        if (to is MissingColumn && counted is not null && binder.Resolve(column, counted) is not Unresolved)
            return;
        if (to is MissingColumn or AmbiguousColumn)
            found.Add(PlacedRefusal.MayBe(column, column.StartOffset + column.FragmentLength));
    }

    private CreateScope At(QueryScope bound) => new(bound, binder, types, _ => null);

    /// <summary>Gives the checks each node in one scope; a subquery is bound in a scope of its own, inside this one.</summary>
    private sealed class Nodes(ExpressionsAtCreate pass, CreateScope scope) : TSqlFragmentVisitor
    {
        public override void Visit(TSqlFragment fragment) => pass.Check(fragment, scope);

        /// <summary>What a window holds is refused before what the arguments of its function hold (observed: <c>RefusedExpressionObservationTests</c>).</summary>
        public override void ExplicitVisit(FunctionCall node)
        {
            if (node?.OverClause is not { } over)
            {
                base.ExplicitVisit(node);
                return;
            }

            var before = pass.found.Count;
            over.Accept(this);
            var held = InOrder([.. pass.found.Skip(before), .. pass.lacking.Where(l => over.StartOffset <= l.At.StartOffset && l.Offset <= over.StartOffset + over.FragmentLength)]).ToList();
            pass.found.RemoveRange(before, pass.found.Count - before);

            // A call with a wrong number of arguments is refused before anything else, wherever it stands.
            pass.found.AddRange(held.Where(f => f.Anywhere));
            var first = held.Find(f => !f.Unsaid);

            // A subquery's clauses aren't checked in the order they are written, so where the first refusal is in one beside another, which comes first isn't told. Its FROM is checked first.
            var isLacking = first is not null && pass.lacking.Contains(first);
            if (held is [{ Unsaid: true }, ..] || (first is not null && !isLacking && ShareAQuery(over, first, held)))
                pass.found.Add(PlacedRefusal.MayBe(node, node.StartOffset));
            if (first is not null)
                pass.found.Add(first with { At = node, Offset = node.StartOffset });
            else
                base.ExplicitVisit(node);
        }

        /// <summary>Whether a subquery of <paramref name="over"/> has <paramref name="first"/> in it and another of <paramref name="held"/>. What it is refused for itself comes after both.</summary>
        private static bool ShareAQuery(OverClause over, PlacedRefusal first, List<PlacedRefusal> held)
        {
            var subqueries = new Subqueries();
            over.Accept(subqueries);
            return subqueries.Found.Exists(q => IsIn(first.At, q) && held.Exists(f => !ReferenceEquals(f, first) && IsIn(f.At, q)));

            static bool IsIn(TSqlFragment at, ScalarSubquery query) => !ReferenceEquals(at, query) && query.StartOffset <= at.StartOffset && at.StartOffset < query.StartOffset + query.FragmentLength;
        }

        public override void ExplicitVisit(ScalarSubquery node) => Subquery(node, exists: false);

        public override void ExplicitVisit(ExistsPredicate node) => Subquery(node?.Subquery, exists: true);

        private void Subquery(ScalarSubquery? subquery, bool exists)
        {
            if (subquery?.QueryExpression is not { } query)
                return;
            var bound = pass.Bind(query, scope.Bound);
            pass.Query(bound, exists: exists);

            // One of several columns is refused where one value is wanted (116), which goes unsaid (observed: UnsaidErrorOrderObservationTests).
            if (!exists && !pass.IsOfOneColumn(bound))
                pass.found.Add(PlacedRefusal.MayBe(subquery, subquery.StartOffset + subquery.FragmentLength));
        }
    }

    private sealed class Values : TSqlFragmentVisitor
    {
        public List<ScalarExpression> Found { get; } = [];

        public override void Visit(ScalarExpression node) => Found.Add(node);
    }

    private sealed class Subqueries : TSqlFragmentVisitor
    {
        public List<ScalarSubquery> Found { get; } = [];

        public override void Visit(ScalarSubquery node) => Found.Add(node);
    }
}
