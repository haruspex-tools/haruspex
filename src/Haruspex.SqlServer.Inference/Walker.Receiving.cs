using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.SqlServer.Inference.ReceivingVariable;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

// A variable set beside a column, UPDATE … SET @v = c = e or SET @v = c op= e: it takes the value the column stores, and SQL Server
// refuses it unless the variable's type holds every value of the column's (ReceivingVariable). When it refuses depends on when the
// table's name is resolved: a permanent table's or a table variable's when the body is compiled, so the module is not created; a
// temporary table's when the statement runs, so a call fails there. A MERGE refuses both forms when it is compiled (10723).
// Observed: ColumnCompoundAssignmentObservationTests; decision 0227.
internal sealed partial class Walker
{
    /// <summary>
    /// The value <c>SET @v = c [op]= e</c> gives the variable: <paramref name="value"/>, the column's new value, as the column stores
    /// it, which the variable then holds unchanged (observed:
    /// A_variable_set_with_a_column_takes_the_value_the_column_stores). Unknown where the column's type, or whether the server
    /// accepts the pair, isn't known.
    /// </summary>
    private Value Received(AssignmentSetClause set, Value value, ScalarExpression? assigned, DmlTarget written, FlowState state, SourceLocation at)
    {
        if (value.Shape is UnknownShape)
            return value;

        // A vector beside a column of its own type: the text or json written is checked against both, and a vector known to hold n is both's.
        if (DimensionsOf(variableShapes.GetValueOrDefault(Resolved(set.Variable).Name, new NeverShape(at))) is { } n
            && ColumnReceiving(set.Column, Binder.WrittenColumn(set.Column), written, state).Type is { } stores && VectorShape(stores, at) is { } vector && DimensionsOf(vector) == n)
        {
            return value;
        }

        var (column, held, why) = Receiving(set, written, state);
        switch (held)
        {
            case Accepted when column is not null:
                var stored = SqlTypes.ToConvertedShape(column, at);
                // A nullable column may store it short, and the variable is given it as it was written.
                return Value.Computed(SqlTypes.AtMostItsLength(stored), Converting(value, stored, at, summaries.Session, assigned));
            case Refused refused:
                return Value.Unknown(Unsupported(IrUnknownReason.Refused, $"{Text(set)} sets {refused.Why}, which SQL Server refuses (error {refused.Error}).", at));
            case Undecided undecided:
                return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {Text(set.Variable)} is not modelled: {undecided.Why}.", at));
            default:
                return Value.Unknown(why ?? Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {Text(set.Variable)} is not modelled.", at));
        }
    }

    /// <summary>
    /// Whether a write to a temporary table sets a variable beside a column the server refuses it with, or sets one column twice
    /// or names it twice in a list (264): the module is created, as the table's name is resolved only when the statement runs, and every call that reaches it
    /// fails there, after the results before it and without reaching CATCH (observed:
    /// A_procedure_setting_a_variable_with_a_column_it_can_not_hold_is_not_created,
    /// A_procedure_setting_a_column_twice_is_not_created,
    /// A_temporary_table_with_a_column_twice_or_a_write_that_names_one_twice_fails_each_call_that_reaches_it). Only names that are surely one count, so that no call is taken to fail
    /// that may not (<see cref="Comparing(DmlTarget)"/>).
    /// </summary>
    /// <returns>What it does that fails, with the error, as <see cref="FailingStatements"/> says it; null where it may run.</returns>
    private string? FailsWhenRun(DataModificationSpecification spec, DmlTarget target, FlowState state) =>
        (spec is UpdateSpecification update && target.Direct is { IsTemporary: true } written ? SetBeside(update, target, written.Text, state) : null)
        ?? NamesTwice(spec, target, target.Direct is { IsTemporary: true } name ? state.Temp(name) as KnownTable : null);

    /// <summary>
    /// Notes a visit to a statement for HAR2113 (<see cref="FailingStatements.Visited"/>). One that fails says nothing where a caller made a temporary table: any later step may rest
    /// on what that one holds, and a caller outside the run may make it otherwise, so that the statement runs (observed:
    /// What_a_callee_does_to_its_caller_s_table_is_said_to_fail_only_where_it_does_whatever_that_table_is). The walk of the procedure by itself, where the run selects it, says it.
    /// </summary>
    private void Visited(SourceLocation at, string? why, bool caught)
    {
        if (why is null || context.Temps.All(t => t.Value is AbsentTable))
            summaries.Failing.Visited(at, why, caught);
    }

    /// <summary>The first variable an <c>UPDATE</c> sets beside a column of the temporary table <paramref name="table"/> that the server refuses it with, and the error of that pair (425, 426, 4187, 549 or 42204), which comes before a column set twice; null where it sets none so.</summary>
    private string? SetBeside(UpdateSpecification update, DmlTarget target, string table, FlowState state)
    {
        foreach (var set in update.SetClauses.OfType<AssignmentSetClause>())
        {
            if (set is { Variable: { } variable, Column: { } column } && Receiving(set, target, state).Held is Refused { Error: var error })
            {
                var name = Text(variable);
                var differs = error == 549 ? $"whose collation is not {name}'s" : $"whose values {name} can't hold";
                return $"sets {name} beside the column {Binder.WrittenColumn(column)} of {table}, {differs}, which SQL Server refuses {FailingStatements.Error(error.ToString(CultureInfo.InvariantCulture))}";
            }
        }

        return null;
    }

    /// <summary>The column of a temporary table that a write names twice (264), as <see cref="FailsWhenRun"/> says it, read from the statement alone; null where it names none so.</summary>
    public string? NamesTwice(TSqlStatement statement) => statement switch
    {
        InsertStatement { InsertSpecification: var insert } => NamesTwice(insert, DmlTarget.Of(insert.Target, null, statement is StatementWithCtesAndXmlNamespaces { WithCtesAndXmlNamespaces: var with } ? with : null, collation), null),
        UpdateStatement { UpdateSpecification: var update } updating => NamesTwice(update, DmlTarget.Of(update.Target, update.FromClause, updating.WithCtesAndXmlNamespaces, collation), null),
        DeleteStatement { DeleteSpecification: var delete } deleting => NamesTwice(delete, DmlTarget.Of(delete.Target, delete.FromClause, deleting.WithCtesAndXmlNamespaces, collation), null),
        MergeStatement { MergeSpecification: var merge } merging when DmlTarget.Of(merge.Target, null, merging.WithCtesAndXmlNamespaces, collation) is var target =>
            NamesTwice(merge, target, null)
            ?? (target.Direct is { IsTemporary: true } written
                ? merge.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>().Select(u => SetTwice(u.SetClauses, SetColumns.Of(merge, null, model.Names), Comparing(target)))
                    .FirstOrDefault(t => t is { Match: NameMatch.Same }) is { Column: var column } ? NamedTwice(column, written.Text) : null
                : null),
        _ => null,
    };

    private string? NamesTwice(DataModificationSpecification spec, DmlTarget target, KnownTable? known)
    {
        if (target.Direct is { IsTemporary: true } written)
        {
            foreach (var list in ListsWritten(spec))
            {
                if (NamedTwice(list, Comparing(target)) is { Match: NameMatch.Same } twice)
                    return NamedTwice(Binder.WrittenColumn(twice.Second), written.Text);
            }

            if (spec is UpdateSpecification update && SetTwice(update.SetClauses, SetColumns.Of(update, Columns(known), model.Names), Comparing(target)) is { Match: NameMatch.Same } set)
                return NamedTwice(set.Column, written.Text);
        }

        return spec.OutputIntoClause is { } into && DmlTarget.Local(into.IntoTable) is { IsTemporary: true } output
            && NamedTwice(into.IntoTableColumns, Comparing(into.IntoTable, null, null)) is { Match: NameMatch.Same } listed
            ? NamedTwice(Binder.WrittenColumn(listed.Second), output.Text)
            : null;
    }

    private static string NamedTwice(string column, string table) => $"names the column {column} of {table} twice, which SQL Server refuses {FailingStatements.Error("264")}";

    /// <summary>The lists of columns a write stores values in; an <c>INSERT</c>'s <c>DEFAULT VALUES</c> stores none and takes one named twice, and a <c>MERGE</c>'s doesn't take it (264).</summary>
    private static IEnumerable<IList<ColumnReferenceExpression>> ListsWritten(DataModificationSpecification spec) => spec switch
    {
        InsertSpecification { InsertSource: not ValuesInsertSource { IsDefaultValues: true } } insert => [insert.Columns],
        MergeSpecification merge => merge.ActionClauses.Select(c => c.Action).OfType<InsertMergeAction>().Select(i => i.Columns),
        _ => [],
    };

    /// <summary>
    /// Whether a statement makes a temporary table with two columns of one name: the module is created, and every call of it fails before it sends anything,
    /// reached or not (2705, observed: A_temporary_table_made_with_a_column_twice_fails_every_call_before_it_sends_anything_reached_or_not). Only the path that reaches
    /// it is ended (docs/decisions/0234).
    /// </summary>
    private static bool MakesTwice(TSqlStatement statement) => MadeTables.IsTemporaryWithAColumnTwice(statement);

    /// <summary>How the columns a write names are compared, and whose collation that rests on, as a message says it.</summary>
    private readonly record struct ColumnNames(Func<string, string, NameMatch> Match, string By);

    /// <summary>
    /// How the columns of a write's target are compared: by the database's collation, but by the server's for a table variable's or a temporary
    /// table's (observed: <c>RefusedNameObservationTests</c>, <c>NameCollationObservationTests</c>). No source records that one, so there only two
    /// names alike as written are surely one, and two that differ in case, or that the database's may take for one, may be.
    /// </summary>
    private ColumnNames Comparing(DmlTarget target)
    {
        if (target is { Direct: null, Temps.Count: 0 })
            return new(model.Names.Compare, $"the database's collation ({model.Names.Describe})");
        return new(InTempdb, "the server's collation, which no project records,");

        NameMatch InTempdb(string one, string other)
        {
            if (NameComparison.Server.Is(one, other))
                return NameMatch.Same;
            return model.Names.May(one, other) || NameComparison.Folds(one, other) ? NameMatch.Unsure : NameMatch.Different;
        }
    }

    /// <summary>As <see cref="Comparing(DmlTarget)"/>, of the target a statement writes.</summary>
    private ColumnNames Comparing(TableReference target, FromClause? from, WithCtesAndXmlNamespaces? with) => Comparing(DmlTarget.Of(target, from, with, collation));

    /// <summary>
    /// The first column a SET list sets a second time, with the clause that set it first, and whether the names are surely one
    /// (<see cref="NameMatch.Same"/>) or may be under a collation not modelled (<see cref="NameMatch.Unsure"/>); null when no two
    /// clauses may set one column. <c>SET @v = c op= e</c> sets <c>c</c> as <c>c op= e</c> does (observed: 264 for
    /// <c>SET @v = i += 1, i += 2</c>), and a property or a method that changes a column sets it too (<see cref="SetColumns"/>). A list with a clause whose
    /// column can't be said, such as a graph table's pseudo column, says nothing here (<see cref="NotCreated"/>).
    /// </summary>
    private static (SetClause First, SetClause Second, string Column, NameMatch Match)? SetTwice(IEnumerable<SetClause> clauses, SetColumns read, ColumnNames compared)
    {
        var columns = new List<(SetClause Clause, string Name)>();
        foreach (var clause in clauses.Where(s => s is not AssignmentSetClause { Column: null }))
        {
            if (read.Column(clause) is not { } name)
                return null;
            columns.Add((clause, name));
        }

        for (var i = 1; i < columns.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (compared.Match(columns[j].Name, columns[i].Name) is var match and not NameMatch.Different)
                    return (columns[j].Clause, columns[i].Clause, columns[i].Name, match);
            }
        }

        return null;
    }

    /// <summary>
    /// The first column a write's column list names again, with its first mention, and whether the names are surely one; null when no two may be,
    /// or the list holds a graph table's pseudo column, such as <c>$from_id</c>, which has no name of its own to compare.
    /// </summary>
    private static (ColumnReferenceExpression First, ColumnReferenceExpression Second, NameMatch Match)? NamedTwice(IList<ColumnReferenceExpression> columns, ColumnNames compared)
    {
        if (!columns.All(Binder.IsNamed))
            return null;
        for (var i = 1; i < columns.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (compared.Match(Binder.WrittenColumn(columns[j]), Binder.WrittenColumn(columns[i])) is var match and not NameMatch.Different)
                    return (columns[j], columns[i], match);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="source"/> may give one value for each of a number of columns: where it surely doesn't, the server refuses the INSERT for that
    /// first (109, 110, 120, 121), or may, as a star's width isn't followed here, and <c>DEFAULT VALUES</c> stores nothing in the columns, which it lets be named twice.
    /// </summary>
    private static bool Counted(InsertSource source, int columns)
    {
        return source switch
        {
            ValuesInsertSource { IsDefaultValues: true } => false,
            ValuesInsertSource values => values.RowValues.All(r => r.ColumnValues.Count == columns),
            SelectInsertSource { Select: { } select } => Queries(select) is QuerySpecification query && query.SelectElements.All(e => e is SelectScalarExpression) && query.SelectElements.Count == columns,
            _ => true,
        };

        static QueryExpression Queries(QueryExpression query) => query switch
        {
            BinaryQueryExpression set => Queries(set.FirstQueryExpression),
            QueryParenthesisExpression parenthesis => Queries(parenthesis.QueryExpression),
            _ => query,
        };
    }

    /// <summary>
    /// The first graph table's pseudo column, such as <c>$from_id</c>, that a write sets or lists where the server refuses it at CREATE,
    /// and why; null where there is none. Observed at 100 and 170 (<c>GraphTableObservationTests.Writes.cs</c>): for a table the write
    /// surely names, one of the project's or a table variable, also through an alias in its <c>FROM</c>, a pseudo column of the table's
    /// own kind (a node table's <c>$node_id</c>, an edge table's <c>$edge_id</c>, <c>$from_id</c> and <c>$to_id</c>) is refused where it
    /// is set (271) and taken where it is listed, and any other is refused either way (207). So it is through a synonym, and any is refused through a view, a CTE or a derived table that
    /// surely has none (<see cref="GivesNoPseudoColumn"/>). A target that may not be there, such as a table the project doesn't have or a temporary table, says nothing: the server creates a write to a missing
    /// table. <c>$rowguid</c> and <c>$identity</c> name a column of the table, which the server sets and lists, so they aren't among
    /// them. The reason gives no error number, as the server reports the first of a SET's refusals in its order, a 264 included.
    /// </summary>
    private (ColumnReferenceExpression Column, string Why)? PseudoColumn(TSqlStatement write) =>
        Targets(write)
            .Select(w => (w.Target, w.From, w.With, Columns: w.Columns.Where(c => GraphPseudoColumns.Of(c.Column.ColumnType) is not null).ToList()))
            .Where(w => w.Columns.Count > 0)
            .SelectMany(w => Known(w.Target, w.From, w.With) is { } table ? w.Columns.Select(c => (c.Column, c.Set, Own: Has(table, GraphPseudoColumns.Of(c.Column.ColumnType))))
                : GivesNoPseudoColumn(w.Target, w.From, w.With) ? w.Columns.Select(c => (c.Column, c.Set, Own: false))
                : [])
            .Where(c => c.Set || !c.Own)
            .OrderBy(c => c.Column.StartOffset)
            .Select(c => ((ColumnReferenceExpression Column, string Why)?)(c.Column, c.Own
                ? "is a pseudo column of the graph table the write changes, which can't be set"
                : "is a pseudo column that what the write names doesn't have"))
            .FirstOrDefault();

    /// <summary>
    /// Whether a write goes through a view, an inline function, a CTE or a derived table of nothing but plain columns, so that it surely has no graph table's pseudo column. One that
    /// selects the pseudo column itself, or a graph table's <c>*</c>, has it.
    /// </summary>
    private bool GivesNoPseudoColumn(TableReference target, FromClause? from, WithCtesAndXmlNamespaces? with) =>
        Storing.Named(target, from, Bound(with), binder) is { Count: > 0 } columns && columns.All(c => c.Column is not null);

    private WrittenColumns Storing => field ??= new(summaries, summaries.OperandTypes);

    /// <summary>The names in force in a statement, its CTEs included.</summary>
    private NameEnvironment Bound(WithCtesAndXmlNamespaces? with) => summaries.OperandTypes.Bind(with, names, binder).Names;

    /// <summary>The columns the clauses of an <c>UPDATE</c> or a <c>MERGE</c> set, read as the server creates the module.</summary>
    private SetColumns Setting(UpdateStatement update) =>
        SetColumns.Of(update.UpdateSpecification, Columns(update.UpdateSpecification.Target, update.UpdateSpecification.FromClause, update.WithCtesAndXmlNamespaces), model.Names);

    private SetColumns Setting(MergeStatement merge) =>
        SetColumns.Of(merge.MergeSpecification, Columns(merge.MergeSpecification.Target, null, merge.WithCtesAndXmlNamespaces), model.Names);

    private List<(string Name, ScalarType? Type)>? Columns(TableReference target, FromClause? from, WithCtesAndXmlNamespaces? with) =>
        Storing.Named(target, from, Bound(with), binder)?.Select(c => (c.Name, TypeOf(c.Column))).ToList();

    private List<(string Name, ScalarType? Type)>? Columns(KnownTable? table) =>
        table?.Columns.Select(c => (c.Name, c.Declaration?.Columns.FirstOrDefault(d => model.Names.Compare(d.Name, c.Name) == NameMatch.Same) is { } declared ? TypeOf(declared) : (c.Value.Shape as ScalarShape)?.BuiltIn)).ToList();

    private ScalarType? TypeOf(Column? column) => TypeOf(column?.Type);

    /// <summary>A declared type, an alias as the type it stands for; null for one that can't be read, as <c>vector(3, float16)</c> can't, and for a table type.</summary>
    private ScalarType? TypeOf(SqlType? type) => type is null ? null : SchemaRules.ResolveType(model, type)?.Scalar ?? (SchemaRules.OwnNamesake(model, type) is null ? ScalarType.Of(type) : null);

    private void Typed(LocalName name, SqlType? type)
    {
        if (TypeOf(type) is { } declared)
            variableTypes[name] = declared;
    }

    private ITable? Known(TableReference target, FromClause? from, WithCtesAndXmlNamespaces? with)
    {
        var bound = Bound(with);
        return binder.WrittenTable(target, from, bound) ?? Storing.ThroughSynonym(target, from, bound, binder);
    }

    /// <summary>Whether <paramref name="table"/> has <paramref name="pseudo"/>: a node table its <c>$node_id</c>, an edge table its other three.</summary>
    private static bool Has(ITable table, GraphPseudoColumn? pseudo) =>
        table is Table { Graph: var kind } && kind == (pseudo == GraphPseudoColumn.NodeId ? GraphKind.Node : GraphKind.Edge);

    /// <summary>Each table a write writes, with the columns it sets (<c>Set</c>) or lists there.</summary>
    private static IEnumerable<(TableReference Target, FromClause? From, WithCtesAndXmlNamespaces? With, IEnumerable<(ColumnReferenceExpression Column, bool Set)> Columns)> Targets(TSqlStatement write)
    {
        switch (write)
        {
            case UpdateStatement { UpdateSpecification: var update } statement:
                yield return (update.Target, update.FromClause, statement.WithCtesAndXmlNamespaces, Sets(update.SetClauses));
                break;
            case InsertStatement { InsertSpecification: var insert } statement:
                yield return (insert.Target, null, statement.WithCtesAndXmlNamespaces, insert.Columns.Select(c => (c, false)));
                break;
            case MergeStatement { MergeSpecification: var merge } statement:
                var actions = merge.ActionClauses.Select(c => c.Action).ToList();
                yield return (merge.Target, null, statement.WithCtesAndXmlNamespaces, [
                    .. actions.OfType<UpdateMergeAction>().SelectMany(u => Sets(u.SetClauses)),
                    .. actions.OfType<InsertMergeAction>().SelectMany(i => i.Columns.Select(c => (c, false))),
                ]);
                break;
        }

        if (Specification(write)?.OutputIntoClause is { } into)
            yield return (into.IntoTable, null, null, into.IntoTableColumns.Select(c => (c, false)));

        static IEnumerable<(ColumnReferenceExpression, bool)> Sets(IEnumerable<SetClause> clauses) =>
            clauses.OfType<AssignmentSetClause>().Where(s => s.Column is not null).Select(s => (s.Column, true));
    }

    /// <summary>What may refuse a list before a column it names twice, by the write it is of.</summary>
    private enum Blocking
    {
        Insert,
        Output,
        Merge,
    }

    /// <summary>
    /// Whether the server gives 264 for a list over <paramref name="into"/> before any error of its columns (observed at 100, 160 and 170: an
    /// <c>INSERT</c> or <c>OUTPUT INTO</c> that names a computed column (271) or a rowversion (273) before the second mention refuses it for that; a
    /// table variable's identity column anywhere in the list gives 1077, in a <c>MERGE</c> too; a column that isn't there, 207). A <c>MERGE</c> of a table is refused for the
    /// column named twice first, whatever the others are. What is not observed, an identity column in an <c>OUTPUT INTO</c>, counts as another error.
    /// </summary>
    private bool Writable(ITable into, IList<ColumnReferenceExpression> columns, int second, Blocking blocking) =>
        Writable(into, [.. columns.Select(c => Binder.AssignedColumn(into, c, target: null, model.Names))], second, blocking);

    private bool Writable(ITable into, IReadOnlyList<Column?> named, int second, Blocking blocking) =>
        !named.Any(c => c is null || (c.IsIdentity && (into is DeclaredTable || blocking == Blocking.Output)))
        && (blocking == Blocking.Merge || !named.Take(second).OfType<Column>().Any(IsMade));

    /// <summary>Whether the server makes a column's values itself, and refuses a write for storing one there (271, 272, 273).</summary>
    private bool IsMade(Column column) => column.IsComputed || SchemaRules.ResolveType(model, column.Type)?.Scalar?.Type == BuiltInType.Timestamp;

    /// <summary>Whether an <c>OUTPUT INTO</c> surely gives one value for each column it lists: the server refuses it first where it doesn't (120, 121).</summary>
    private static bool Counted(OutputIntoClause into) =>
        into.SelectColumns.All(e => e is SelectScalarExpression) && into.SelectColumns.Count == into.IntoTableColumns.Count;

    private static DataModificationSpecification? Specification(TSqlStatement write) => write switch
    {
        InsertStatement insert => insert.InsertSpecification,
        UpdateStatement update => update.UpdateSpecification,
        DeleteStatement delete => delete.DeleteSpecification,
        MergeStatement merge => merge.MergeSpecification,
        _ => null,
    };

    /// <summary>Each list of columns a write to a table that is there at CREATE stores values in, with what it is called.</summary>
    private IEnumerable<(string What, IList<ColumnReferenceExpression> Columns, ColumnNames Compared)> Lists(TSqlStatement write)
    {
        if (write is InsertStatement { InsertSpecification: { InsertSource: not ValuesInsertSource { IsDefaultValues: true } } insert } statement && !Temporary(insert.Target, statement.WithCtesAndXmlNamespaces))
            yield return ("the INSERT", insert.Columns, Comparing(insert.Target, null, statement.WithCtesAndXmlNamespaces));
        if (write is MergeStatement { MergeSpecification: var merge } merging && !Temporary(merge.Target, merging.WithCtesAndXmlNamespaces))
        {
            foreach (var action in merge.ActionClauses.Select(c => c.Action).OfType<InsertMergeAction>())
                yield return ("the MERGE's INSERT", action.Columns, Comparing(merge.Target, null, merging.WithCtesAndXmlNamespaces));
        }

        if (Specification(write)?.OutputIntoClause is { } into && !Temporary(into.IntoTable, null))
            yield return ("the OUTPUT INTO", into.IntoTableColumns, Comparing(into.IntoTable, null, null));
    }

    /// <summary>The reason a SET list that sets one column twice gives, ending in <paramref name="refusal"/>.</summary>
    private static string Twice((SetClause First, SetClause Second, string Column, NameMatch Match) twice, string by, string refusal) =>
        twice.Match == NameMatch.Same
            ? $"{Text(twice.First)} and {Text(twice.Second)} both set the column {twice.Column}, which SQL Server refuses (error 264), so {refusal}."
            : $"{Text(twice.First)} and {Text(twice.Second)} may set one column, as {by} may take their names for one, which SQL Server refuses (error 264), so {refusal}.";

    /// <summary>
    /// Why the body may not be created where the database's collation may take two columns a SET list sets for one (264): reached
    /// or not, since the server compiles the whole body at CREATE. Null where none may. What surely refuses the body is found by
    /// <see cref="RefusalsAtCreate"/>, in its place in the server's order.
    /// </summary>
    private UnknownShape? NotCreated(StatementList statements)
    {
        var writes = new Writes();
        statements.Accept(writes);
        var refusal = ofProject ? "the procedure cannot be created" : "the file cannot be run";
        foreach (var write in writes.Found)
        {
            if (PseudoColumn(write) is var (pseudo, why))
                return Unsupported(IrUnknownReason.Refused, $"{Text(pseudo)} {why}, which SQL Server refuses at CREATE, so {refusal}.", At(pseudo));
            var compared = write switch
            {
                MergeStatement merge => Comparing(merge.MergeSpecification.Target, null, merge.WithCtesAndXmlNamespaces),
                UpdateStatement { UpdateSpecification: var spec } update => Comparing(spec.Target, spec.FromClause, update.WithCtesAndXmlNamespaces),
                _ => default,
            };
            var twice = write switch
            {
                MergeStatement merge when !Temporary(merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces) =>
                    merge.MergeSpecification.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>().Select(u => SetTwice(u.SetClauses, Setting(merge), compared)).FirstOrDefault(t => t is not null),
                UpdateStatement { UpdateSpecification: var spec } update
                    when DmlTarget.Of(spec.Target, spec.FromClause, update.WithCtesAndXmlNamespaces, collation) is { Unmodelled: null, Direct: not { IsTemporary: true } } =>
                    SetTwice(spec.SetClauses, Setting(update), compared),
                _ => null,
            };
            if (twice is { Match: NameMatch.Unsure } unsure)
                return Unsupported(IrUnknownReason.Refused, Twice(unsure, compared.By, refusal), At(unsure.Second));
            if (Lists(write).Select(l => (l.What, l.Compared.By, Named: NamedTwice(l.Columns, l.Compared))).FirstOrDefault(l => l.Named is { Match: NameMatch.Unsure }) is { Named: var (first, second, _) } list)
            {
                return Unsupported(
                    IrUnknownReason.Refused,
                    $"{list.What} names {Text(first)} and {Text(second)}, which may be one column, as {list.By} may take their names for one, which SQL Server refuses (error 264), so {refusal}.",
                    At(second));
            }
        }

        return null;
    }

    /// <summary>
    /// What surely refuses a body at CREATE among its writes, anywhere in it, reached or not (observed:
    /// <c>RefusedObjectObservationTests.Assignments</c>): an UPDATE of a permanent table or a table variable that sets a variable beside
    /// a column it can't hold, or such an UPDATE or MERGE that sets one column twice (264), or an INSERT or OUTPUT INTO whose list names one twice (264), each in its place in the server's order;
    /// and, before anything is bound, a MERGE that sets a variable beside a column (10723) or takes one action twice (10714), whatever it writes.
    /// </summary>
    /// <remarks>
    /// The server checks an UPDATE's SET clauses after its FROM and WHERE, a variable a clause can't hold as it binds that clause and
    /// a column set twice once it has bound them all, clause by clause with what each column can't hold (<see cref="ConversionRefusals"/>); a MERGE's column set twice after its USING and before what its SET's values
    /// hold. So a variable's refusal is placed at the end of its clause, an UPDATE's 264 at the end of the clause that sets the column again, among
    /// what the UPDATE stores, and a MERGE's at the start of its action. A list's is placed at the second mention, among what the write stores
    /// (observed: <c>RefusedConversionObservationTests</c>).
    /// </remarks>
    /// <param name="parameters">The module's parameters.</param>
    /// <param name="statements">Its body.</param>
    /// <param name="returnTable">A multi-statement function's return table, or null.</param>
    internal (IReadOnlyList<PlacedRefusal> Placed, PlacedRefusal? Parsed) RefusalsAtCreate(IReadOnlyList<Parameter> parameters, StatementList statements, DeclaredTable? returnTable)
    {
        var declarations = binder.Declarations(parameters, statements, returnTable);
        foreach (var declared in declarations.Parameters)
        {
            variableShapes[new LocalName(declared.Name)] = typer.DeclaredShape(declared.Type, declared.At, new LocalName(declared.Name), out _);
            Typed(new LocalName(declared.Name), declared.Type);
        }

        foreach (var variable in declarations.Variables)
        {
            variableShapes[variable.Name] = typer.DeclaredShape(variable.Type, variable.At, variable.Name, out _);
            Typed(variable.Name, variable.Type);
        }

        names = NameEnvironment.Empty.WithDeclarations(declarations);

        var writes = new Writes();
        statements.Accept(writes);
        var placed = new List<PlacedRefusal>();
        PlacedRefusal? parsed = null;
        foreach (var write in writes.Found)
        {
            switch (write)
            {
                case MergeStatement merge:
                    var actions = merge.MergeSpecification.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>().ToList();
                    if (actions.SelectMany(u => u.SetClauses).OfType<AssignmentSetClause>().FirstOrDefault(s => s is { Variable: not null, Column: not null }) is { } set)
                    {
                        Parsed(new PlacedRefusal(set, set.StartOffset + set.FragmentLength, new ModuleRefusal($"{Text(set)} sets a variable with a column in a MERGE, which SQL Server refuses (error 10723)", "set the variable in a statement of its own")));
                    }

                    // Where both end, the SET is parsed first.
                    if (ActionTwice(merge.MergeSpecification) is { } again)
                        Parsed(again);

                    // After what it reads and before its ON. The CTE may have a fault of its own that isn't looked for, such as columns of two types (240).
                    if (ModuleRefusal.ObservedAt(model.CompatibilityLevel) && DmlTarget.Recursive(merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces, model.Names) is { } itself)
                    {
                        var why = new ModuleRefusal($"the MERGE writes to the recursive CTE {itself.ExpressionName.Value}, which SQL Server refuses (error 4417)", "write to the table itself") { OverMissingFunctions = true };
                        placed.Add(new PlacedRefusal(merge.MergeSpecification.SearchCondition, 0, why.AfterAnother()));
                    }

                    if (!Temporary(merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces))
                    {
                        // An INSERT's column named twice is found before an UPDATE's set twice, whichever is written first.
                        foreach (var action in merge.MergeSpecification.ActionClauses.Select(c => c.Action).OfType<InsertMergeAction>())
                        {
                            if (action.Source is { } source && Repeated("the MERGE's INSERT", action.Columns, merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces, source, Blocking.Merge) is { } named)
                                placed.Add(new PlacedRefusal(action, 0, named.Why));
                        }

                        var written = DmlTarget.Of(merge.MergeSpecification.Target, null, merge.WithCtesAndXmlNamespaces, collation);
                        if (merge.MergeSpecification.TableAlias is { Value: var alias })
                            written = written with { Known = alias, Schema = null, HasAlias = true, FunctionName = null };
                        var columns = Storing.Named(merge.MergeSpecification.Target, null, Bound(merge.WithCtesAndXmlNamespaces), binder);

                        // A column that isn't there is found by its place among those of another source, and an INSERT's before either (207).
                        var isLater = !merge.MergeSpecification.ActionClauses.Select(c => c.Action).OfType<InsertMergeAction>().SelectMany(i => i.Columns).All(c => IsThere(c, columns)) || HistoryFinder.IsIn(merge);
                        foreach (var action in actions)
                        {
                            foreach (var clause in action.SetClauses.OfType<AssignmentSetClause>().Where(s => s is { Variable: null, Column: not null }))
                            {
                                if (OfAnother("MERGE", clause, written, columns, action, action.StartOffset, isLater) is { } another)
                                    placed.Add(another);
                                isLater |= !IsThere(clause.Column, columns);

                                // One the target surely lacks is refused (207) before anything the MERGE's values are refused for, and nothing is said of it.
                                if (columns is not null && Binder.IsNamed(clause.Column) && !IsThere(clause.Column, columns) && !columns.Any(c => SetColumns.OfProperty(clause.Column, null, [c.Name], model.Names) is not null))
                                    placed.Add(PlacedRefusal.MayBe(action, action.StartOffset));
                            }

                            if (SetTwice(action.SetClauses, Setting(merge), Comparing(merge.MergeSpecification.Target, null, merge.WithCtesAndXmlNamespaces)) is { Match: NameMatch.Same } twice)
                                placed.Add(new PlacedRefusal(action, action.StartOffset, Twice(twice)));
                        }

                        // Two names of one column are found once every value is bound, and a value one of them can't store may be found first.
                        if (ModuleRefusal.ObservedAt(model.CompatibilityLevel) && Storing.MergedTwice(merge.MergeSpecification, Bound(merge.WithCtesAndXmlNamespaces), binder) is var (one, other))
                            placed.Add(new PlacedRefusal(merge.MergeSpecification.ActionClauses[^1], merge.MergeSpecification.StartOffset, OneColumn("the MERGE", one, other, FailingStatements.Error("264"))) { StoredBy = merge.MergeSpecification });
                    }

                    break;
                case UpdateStatement { UpdateSpecification: var spec } update:
                    if (SetAs(update) is var (setting, repeated))
                        placed.Add(new PlacedRefusal(repeated, repeated.StartOffset + repeated.FragmentLength, setting) { StoredBy = spec });
                    var target = DmlTarget.Of(spec.Target, spec.FromClause, update.WithCtesAndXmlNamespaces, collation);
                    if (target.Direct is { IsTemporary: true } || spec.SetClauses.Count == 0)
                        continue;
                    var isOlder = DmlTarget.Source(spec.Target, spec.FromClause, model.Names) is NamedTableReference { TemporalClause: not null };
                    var writable = Storing.Named(spec.Target, spec.FromClause, Bound(update.WithCtesAndXmlNamespaces), binder);
                    var isAfterAnother = false;
                    foreach (var clause in spec.SetClauses.OfType<AssignmentSetClause>().Where(s => s.Column is not null))
                    {
                        // The server finds it before anything else of the SET but a name that isn't the target's (107, 207, 4104), wherever the clause is, and through a view that can't take the
                        // rest of the SET too.
                        var isKnown = Binder.IsNamed(clause.Column) && target.Holds(clause.Column, model.Names)
                            && writable?.FirstOrDefault(c => model.Names.Is(c.Name, Binder.WrittenColumn(clause.Column))) is { Name: not null } column && (clause.Variable is null || column.Column is not null);
                        var held = clause.Variable is not null && isKnown && !isOlder ? Receiving(clause, target, null, StoredBy(spec, clause.Column, update.WithCtesAndXmlNamespaces)).Held : null;
                        if (held is Refused refused)
                        {
                            var remedy = refused.Error == 549 ? "set the variable in a statement of its own" : "declare the variable with the column's type";
                            var why = new ModuleRefusal($"{Text(clause)} sets {refused.Why}, which SQL Server refuses (error {refused.Error})", remedy) { OverMissingFunctions = true };
                            placed.Add(new PlacedRefusal(clause, spec.SetClauses[0].StartOffset, isAfterAnother ? why.AfterAnother() : why) { OfAnUnreadClause = true });
                        }
                        else if (clause.Variable is not null && held is not Accepted)
                        {
                            // Beside an expression's column, a computed one, one of a table's history or another name's, the server may refuse it for what isn't worked out here.
                            placed.Add(PlacedRefusal.MayBe(clause, spec.SetClauses[0].StartOffset) with { OfAnUnreadClause = true });
                            isAfterAnother = true;
                        }
                        else if (OfAnother("UPDATE", clause, target, writable, clause, spec.SetClauses[0].StartOffset, isAfterAnother || HistoryFinder.IsIn(update)) is { } another)
                        {
                            placed.Add(another with { OfAnUnreadClause = true });
                        }

                        isAfterAnother |= !isKnown;
                    }

                    if (target.Unmodelled is not null)
                        continue;
                    if (SetTwice(spec.SetClauses, Setting(update), Comparing(target)) is { Match: NameMatch.Same } doubled)
                        placed.Add(new PlacedRefusal(doubled.Second, doubled.Second.StartOffset + doubled.Second.FragmentLength, Twice(doubled)) { StoredBy = spec });

                    break;
                case InsertStatement { InsertSpecification: var insert } statement
                    when insert.InsertSource is { } source && Repeated("the INSERT", insert.Columns, insert.Target, statement.WithCtesAndXmlNamespaces, source, Blocking.Insert) is var (why, end):
                    placed.Add(new PlacedRefusal(source, end, why) { StoredBy = insert });
                    break;
            }

            // What an OUTPUT stores comes after what the write does.
            if (Specification(write)?.OutputIntoClause is { } into && Counted(into) && Repeated("the OUTPUT INTO", into.IntoTableColumns, into.IntoTable, null, null, Blocking.Output) is var (stored, last))
                placed.Add(new PlacedRefusal(into, last, stored));
        }

        return (placed, parsed);

        bool IsThere(ColumnReferenceExpression column, IReadOnlyList<(string Name, Column? Column)>? named) =>
            Binder.IsNamed(column) && Binder.WrittenColumn(column) is var name && named?.Any(c => model.Names.Is(c.Name, name)) == true;

        // A clause that sets a column of another source than what the write writes, or of none, whatever else it sets and whether or not the target takes it. Where it only may, as by a name
        // of four parts, nothing is said of it, and what comes after isn't surely the first error.
        PlacedRefusal? OfAnother(string what, AssignmentSetClause clause, DmlTarget target, IReadOnlyList<(string Name, Column? Column)>? named, TSqlFragment at, int offset, bool isLater)
        {
            if (!ModuleRefusal.ObservedAt(model.CompatibilityLevel) || named is null || !Binder.IsNamed(clause.Column) || target.Holds(clause.Column, model.Names))
                return null;
            if (!target.SurelyLacks(clause.Column, named.Select(c => c.Name), model.Names))
                return named.Any(c => SetColumns.OfProperty(clause.Column, null, [c.Name], model.Names) is not null) ? null : PlacedRefusal.MayBe(at, offset);
            var why = new ModuleRefusal($"{Text(clause)} sets {Text(clause.Column)}, not a column of the {what}'s target, which SQL Server refuses (error 4104)", "name a column of the target, alone or by the target's name") { OverMissingFunctions = true };
            return new PlacedRefusal(at, offset, isLater ? why.AfterAnother() : why);
        }

        // The table's column a SET stores a value in through a view or the like, by itself, whatever else the SET stores.
        Column? StoredBy(UpdateSpecification spec, ColumnReferenceExpression column, WithCtesAndXmlNamespaces? with) =>
            Bound(with) is var bound && binder.WrittenTable(spec.Target, spec.FromClause, bound) is null
            && Storing.Of(spec.Target, spec.FromClause, [column], bound, binder, DmlTarget.KnownAs(spec, model.Names)) is [var into]
                ? into.Column
                : null;

        // The columns a list surely names twice, and where it names the second; null where the server may give another error first.
        (ModuleRefusal Why, int End)? Repeated(string what, IList<ColumnReferenceExpression> columns, TableReference target, WithCtesAndXmlNamespaces? with, InsertSource? source, Blocking blocking)
        {
            if (!ModuleRefusal.ObservedAt(model.CompatibilityLevel))
                return null;
            var bound = Bound(with);
            var into = binder.WrittenTable(target, null, bound);
            if (into is null && blocking != Blocking.Output)
                return Storing.Of(target, null, columns, bound, binder) is { } stored ? Through(stored, what, columns, source, blocking) : ByName();
            return into is not null && (source is null || Counts(source, columns.Count, blocking)) && NamedTwice(columns, Comparing(target, null, with)) is (_, var second, NameMatch.Same)
                && Writable(into, columns, columns.IndexOf(second), blocking) ? (Named(what, second), End(second)) : null;

            // A MERGE's INSERT is refused for a name written twice whatever its columns are, an expression's or behind a DISTINCT, once each name is known to be one.
            (ModuleRefusal Why, int End)? ByName() =>
                blocking == Blocking.Merge && source is not null && Counts(source, columns.Count, blocking) && Storing.HasNames(target, columns, bound, binder)
                && NamedTwice(columns, Comparing(target, null, with)) is (_, var again, NameMatch.Same)
                    ? (Named(what, again), End(again))
                    : null;
        }

        // As above, of the columns a write stores its values in through a view, an inline function, a CTE or a synonym. A MERGE's by two names is found later (MergedTwice).
        (ModuleRefusal Why, int End)? Through(IReadOnlyList<StoredColumn>? stored, string what, IList<ColumnReferenceExpression> columns, InsertSource? source, Blocking blocking)
        {
            if (stored is null || source is null || !Counts(source, stored.Count, blocking)
                || StoredColumn.Twice(stored, DmlEvents.Insert, byName: blocking == Blocking.Merge) is not var (first, second)
                || !Writable(stored[second].Table, [.. stored.Select(c => c.Column)], second, blocking))
            {
                return null;
            }

            if (columns.Count > 0 && stored[first].Name == stored[second].Name)
                return (Named(what, columns[second]), End(columns[second]));

            // Where no column is named, each value's conversion is placed at the end of what gives them, and those of the columns before it are found first.
            return blocking == Blocking.Merge ? null : (OneColumn(what, stored[first], stored[second], "(error 264)"), columns.Count > 0 ? End(columns[second]) : End(source) + 1);
        }

        static bool Counts(InsertSource source, int columns, Blocking blocking) => (blocking == Blocking.Merge && source is ValuesInsertSource { IsDefaultValues: true }) || Counted(source, columns);

        static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

        static ModuleRefusal Named(string what, ColumnReferenceExpression second) =>
            new($"{what} names the column {Binder.WrittenColumn(second)} twice, which SQL Server refuses (error 264)", "name each column once") { OverMissingFunctions = true };

        static ModuleRefusal OneColumn(string what, StoredColumn first, StoredColumn second, string error) =>
            new($"{what} stores values in {first.Name} and {second.Name}, which are both the column {second.Column.Name} of one table, which SQL Server refuses {error}", "store one value in it") { OverMissingFunctions = true };

        // The clause of an UPDATE through another source that sets a column again by another name, which the server finds as it finds one named twice. So is one an UPDATE of a function
        // names twice, which isn't found below.
        (ModuleRefusal Why, SetClause Second)? SetAs(UpdateStatement update)
        {
            var spec = update.UpdateSpecification;
            var clauses = ConversionRefusals.Setting(spec.SetClauses);
            var bound = Bound(update.WithCtesAndXmlNamespaces);

            // A SET that stores no value itself, only variables or .WRITE, names no column here, which would ask for all of them.
            if (clauses.Count == 0 || !ModuleRefusal.ObservedAt(model.CompatibilityLevel) || binder.WrittenTable(spec.Target, spec.FromClause, bound) is not null
                || Storing.Of(spec.Target, spec.FromClause, [.. clauses.Select(c => c.Column)], bound, binder, DmlTarget.KnownAs(spec, model.Names)) is not { } stored
                || StoredColumn.Twice(stored, DmlEvents.Update) is not var (first, second) || (stored[first].Name == stored[second].Name && spec.Target is not SchemaObjectFunctionTableReference)
                || stored.Take(second + 1).Any(c => c.Column.IsIdentity || IsMade(c.Column)))
            {
                return null;
            }

            return (new($"{Text(clauses[first])} and {Text(clauses[second])} both set the column {stored[second].Column.Name} of one table, which SQL Server refuses (error 264)", "set the column once") { OverMissingFunctions = true }, clauses[second]);
        }

        void Parsed(PlacedRefusal found) => parsed = parsed is { } before && before.Offset <= found.Offset ? before : found;
    }

    /// <summary>
    /// The refusal of a MERGE that takes one action twice for rows of one kind (10714), which the server finds as it parses, at the second one's end,
    /// whatever it names (observed: <c>RefusedOperatorObservationTests</c>).
    /// </summary>
    private static PlacedRefusal? ActionTwice(MergeSpecification merge)
    {
        var taken = new HashSet<(MergeCondition, Type)>();
        foreach (var clause in merge.ActionClauses)
        {
            var condition = clause.Condition == MergeCondition.NotMatchedByTarget ? MergeCondition.NotMatched : clause.Condition;
            if (taken.Add((condition, clause.Action.GetType())))
                continue;
            var action = clause.Action switch { UpdateMergeAction => "UPDATE", DeleteMergeAction => "DELETE", _ => "INSERT" };
            var when = condition switch { MergeCondition.Matched => "WHEN MATCHED", MergeCondition.NotMatched => "WHEN NOT MATCHED", _ => "WHEN NOT MATCHED BY SOURCE" };
            return new PlacedRefusal(merge, clause.StartOffset + clause.FragmentLength, new ModuleRefusal($"the MERGE has {action} in two {when} clauses, which SQL Server refuses (error 10714)", "write each action once for each WHEN, with a CASE where its values differ"));
        }

        return null;
    }

    /// <summary>The refusal of a SET list that surely sets one column twice (264).</summary>
    private static ModuleRefusal Twice((SetClause First, SetClause Second, string Column, NameMatch Match) twice) =>
        new($"{Text(twice.First)} and {Text(twice.Second)} both set the column {twice.Column}, which SQL Server refuses (error 264)", "set each column once") { OverMissingFunctions = true };

    /// <summary>
    /// The column's type, and whether the server accepts the variable beside it; with no type where the column's isn't known here
    /// (a temporary table when <paramref name="state"/> is null, a view, a table not of the project), and why.
    /// </summary>
    /// <param name="set">The clause that sets the variable beside the column.</param>
    /// <param name="written">What is written.</param>
    /// <param name="state">The state the write runs in, or null for the module as it is created.</param>
    /// <param name="through">The table's column that is written through a view or the like, where that is known.</param>
    private (ScalarType? Column, Held? Held, UnknownShape? Why) Receiving(AssignmentSetClause set, DmlTarget written, FlowState? state, Column? through = null)
    {
        var at = At(set);
        var variable = Resolved(set.Variable).Name;
        var name = Binder.WrittenColumn(set.Column);
        var (column, collation) = through is null ? ColumnReceiving(set.Column, name, written, state) : (TypeOf(through), Collated.Declared(through.Collation, Collated.Database));
        if (variableShapes.GetValueOrDefault(variable) is not ScalarShape { BuiltIn: { } type })
        {
            // A json, a vector or another whose shape is not a scalar's is refused as any is, but what it holds where the server accepts it is not followed here.
            return variableTypes.GetValueOrDefault(variable) is { } other && column is not null && Check(other, variable.Text, column, name, collation, model.DefaultCollation) is Refused refused
                ? (column, refused, null)
                : (null, null, Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {variable} is not modelled: its type is not one a column's is compared with.", at));
        }

        return column is null
            ? (null, null, Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {variable} is not modelled: the type of the column {name} is not known here.", at))
            : (column, Check(type, variable.Text, column, name, collation, model.DefaultCollation), null);
    }

    /// <summary>The type and collation of the column <paramref name="name"/> of the table written, where they are known: not for one of another name than the target's, or a property of a column, beside which no variable is set (107).</summary>
    private (ScalarType? Type, Collated Collation) ColumnReceiving(ColumnReferenceExpression set, string name, DmlTarget written, FlowState? state)
    {
        var unknown = new Collated(false, null);
        if (!written.Holds(set, model.Names))
            return (null, unknown);
        switch (written)
        {
            // A temporary table's string column takes tempdb's collation, the server's, unless it is declared with another; one
            // SELECT … INTO made takes its query's, which is not followed (Inference README, "Collation").
            case { Direct: { IsTemporary: true } temporary } when state?.Temp(temporary) is KnownTable table:
                var i = table.IndexOf(name);
                if (i < 0)
                    return (null, unknown);
                var column = table.Columns[i];
                var declared = column.Declaration?.Columns.FirstOrDefault(c => NameComparison.Folds(c.Name, column.Name));
                return ((column.Value.Shape as ScalarShape)?.BuiltIn ?? (column.IsComputed ? null : TypeOf(declared)), declared is null ? unknown : Collated.Declared(declared.Collation, unknown));
            case { Direct: { IsVariable: true } variable } when names.TableVariable(variable)?.Declaration is { } declaration:
                return Declared(declaration.Columns, name);
            case { Direct: null, Named: { } named } when binder.TableWritten(named) is { } table:
                return Declared(table.Columns, name);
            default:
                return (null, unknown);
        }

        // A permanent table's or a table variable's column takes the database's collation unless it is declared with another.
        (ScalarType? Type, Collated Collation) Declared(IEnumerable<Column> columns, string name) =>
            columns.FirstOrDefault(c => NameComparison.Folds(c.Name, name)) is { } column
                ? (TypeOf(column), Collated.Declared(column.Collation, Collated.Database))
                : (null, unknown);
    }

    /// <summary>Whether a MERGE writes a temporary table, whose name is resolved only when the statement runs.</summary>
    private bool Temporary(TableReference target, WithCtesAndXmlNamespaces? with) =>
        DmlTarget.Of(target, null, with, collation).Direct is { IsTemporary: true };

    /// <summary>Whether a statement reads a table <c>FOR SYSTEM_TIME</c>, which the server refuses before the names of a <c>SET</c> where the table has no history (13544).</summary>
    private sealed class HistoryFinder : TSqlFragmentVisitor
    {
        private bool isFound;

        public static bool IsIn(TSqlStatement statement)
        {
            var finder = new HistoryFinder();
            statement.Accept(finder);
            return finder.isFound;
        }

        public override void Visit(TemporalClause node) => isFound = true;
    }

    /// <summary>Every write of a body, in the order they are written.</summary>
    private sealed class Writes : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Found { get; } = [];

        public override void Visit(UpdateStatement node) => Found.Add(node);

        public override void Visit(MergeStatement node) => Found.Add(node);

        public override void Visit(InsertStatement node) => Found.Add(node);

        public override void Visit(DeleteStatement node) => Found.Add(node);
    }
}
