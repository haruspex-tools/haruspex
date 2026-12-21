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
        var (column, held, why) = Receiving(set, written, state);
        switch (held)
        {
            case Accepted when column is not null:
                var stored = SqlTypes.ToConvertedShape(column, at);
                return Value.Computed(stored, Converting(value, stored, at, summaries.Session, assigned));
            case Refused refused:
                return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedStatement, $"{Text(set)} sets {refused.Why}, which SQL Server refuses (error {refused.Error}).", at));
            case Undecided undecided:
                return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {Text(set.Variable)} is not modelled: {undecided.Why}.", at));
            default:
                return Value.Unknown(why ?? Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {Text(set.Variable)} is not modelled.", at));
        }
    }

    /// <summary>
    /// Whether a write to a temporary table sets a variable beside a column the server refuses it with, or sets one column twice
    /// (264): the module is created, as the table's name is resolved only when the statement runs, and every call that reaches it
    /// fails there, after the results before it and without reaching CATCH (observed:
    /// A_procedure_setting_a_variable_with_a_column_it_can_not_hold_is_not_created,
    /// A_procedure_setting_a_column_twice_is_not_created). Only names that are surely one count, so that no call is taken to fail
    /// that may not.
    /// </summary>
    private bool FailsWhenRun(DataModificationSpecification spec, DmlTarget target, FlowState state) =>
        spec is UpdateSpecification update && target.Direct is { IsTemporary: true }
        && (SetTwice(update.SetClauses) is { Match: NameMatch.Same }
            || update.SetClauses.OfType<AssignmentSetClause>().Any(s => s is { Variable: not null, Column: not null } && Receiving(s, target, state).Held is Refused));

    /// <summary>
    /// The first column a SET list sets a second time, with the clause that set it first, and whether the names are surely one
    /// (<see cref="NameMatch.Same"/>) or may be under a collation not modelled (<see cref="NameMatch.Unsure"/>); null when no two
    /// clauses may set one column. <c>SET @v = c op= e</c> sets <c>c</c> as <c>c op= e</c> does (observed: 264 for
    /// <c>SET @v = i += 1, i += 2</c>).
    /// </summary>
    private (AssignmentSetClause First, AssignmentSetClause Second, NameMatch Match)? SetTwice(IEnumerable<SetClause> clauses)
    {
        var columns = clauses.OfType<AssignmentSetClause>().Where(s => s.Column is not null).ToList();
        for (var i = 1; i < columns.Count; i++)
        {
            var name = Binder.WrittenColumn(columns[i].Column);
            for (var j = 0; j < i; j++)
            {
                if (model.Names.Compare(Binder.WrittenColumn(columns[j].Column), name) is var match and not NameMatch.Different)
                    return (columns[j], columns[i], match);
            }
        }

        return null;
    }

    /// <summary>The reason a SET list that sets one column twice gives, ending in <paramref name="refusal"/>.</summary>
    private string Twice((AssignmentSetClause First, AssignmentSetClause Second, NameMatch Match) twice, string refusal) =>
        twice.Match == NameMatch.Same
            ? $"{Text(twice.First)} and {Text(twice.Second)} both set the column {Binder.WrittenColumn(twice.Second.Column)}, which SQL Server refuses (error 264), so {refusal}."
            : $"{Text(twice.First)} and {Text(twice.Second)} may set one column, as the database's collation ({model.Names.Describe}) may take their names for one, which SQL Server refuses (error 264), so {refusal}.";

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
            var twice = write switch
            {
                MergeStatement merge when !Temporary(merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces) =>
                    merge.MergeSpecification.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>().Select(u => SetTwice(u.SetClauses)).FirstOrDefault(t => t is not null),
                UpdateStatement { UpdateSpecification: var spec } update
                    when DmlTarget.Of(spec.Target, spec.FromClause, update.WithCtesAndXmlNamespaces, collation) is { Unmodelled: null, Direct: not { IsTemporary: true } } =>
                    SetTwice(spec.SetClauses),
                _ => null,
            };
            if (twice is { Match: NameMatch.Unsure } unsure)
                return Unsupported(IrUnknownReason.UnsupportedStatement, Twice(unsure, refusal), At(unsure.Second));
        }

        return null;
    }

    /// <summary>
    /// What surely refuses a body at CREATE among its writes, anywhere in it, reached or not (observed:
    /// <c>BindingObservationTests.RefusedAssignments</c>): an UPDATE of a permanent table or a table variable that sets a variable beside
    /// a column it can't hold, or such an UPDATE or MERGE that sets one column twice (264), each in its place in the server's order;
    /// and, before anything is bound, a MERGE that sets a variable beside a column (10723) or takes one action twice (10714), whatever it writes.
    /// </summary>
    /// <remarks>
    /// The server checks an UPDATE's SET clauses after its FROM and WHERE, a variable a clause can't hold as it binds that clause and
    /// a column set twice once it has bound them all; a MERGE's column set twice after its USING and before what its SET's values
    /// hold. So a variable's refusal is placed at the end of its clause, an UPDATE's 264 after the last clause, and a MERGE's at the
    /// start of its action.
    /// </remarks>
    /// <param name="parameters">The module's parameters.</param>
    /// <param name="statements">Its body.</param>
    /// <param name="returnTable">A multi-statement function's return table, or null.</param>
    internal (IReadOnlyList<PlacedRefusal> Placed, PlacedRefusal? Parsed) RefusalsAtCreate(IReadOnlyList<Parameter> parameters, StatementList statements, DeclaredTable? returnTable)
    {
        var declarations = binder.Declarations(parameters, statements, returnTable);
        foreach (var declared in declarations.Parameters)
            variableShapes[new LocalName(declared.Name)] = typer.DeclaredShape(declared.Type, declared.At, new LocalName(declared.Name), out _);
        foreach (var variable in declarations.Variables)
            variableShapes[variable.Name] = typer.DeclaredShape(variable.Type, variable.At, variable.Name, out _);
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
                    if (ActionTwice(merge.MergeSpecification) is { } again)
                        Parsed(again);
                    if (actions.SelectMany(u => u.SetClauses).OfType<AssignmentSetClause>().FirstOrDefault(s => s is { Variable: not null, Column: not null }) is { } set)
                    {
                        Parsed(new PlacedRefusal(set, set.StartOffset, new ModuleRefusal($"{Text(set)} sets a variable with a column in a MERGE, which SQL Server refuses (error 10723)", "set the variable in a statement of its own")));
                    }

                    if (!Temporary(merge.MergeSpecification.Target, merge.WithCtesAndXmlNamespaces))
                    {
                        foreach (var action in actions)
                        {
                            if (SetTwice(action.SetClauses) is { Match: NameMatch.Same } twice)
                                placed.Add(new PlacedRefusal(action, action.StartOffset, Twice(twice)));
                        }
                    }

                    break;
                case UpdateStatement { UpdateSpecification: var spec } update:
                    var target = DmlTarget.Of(spec.Target, spec.FromClause, update.WithCtesAndXmlNamespaces, collation);
                    if (target.Unmodelled is not null || target.Direct is { IsTemporary: true } || spec.SetClauses.Count == 0)
                        continue;
                    var last = spec.SetClauses[^1];
                    if (SetTwice(spec.SetClauses) is { Match: NameMatch.Same } doubled)
                        placed.Add(new PlacedRefusal(last, last.StartOffset + last.FragmentLength + 1, Twice(doubled)));
                    foreach (var clause in spec.SetClauses.OfType<AssignmentSetClause>().Where(s => s is { Variable: not null, Column: not null }))
                    {
                        if (Receiving(clause, target, null).Held is Refused refused)
                        {
                            var remedy = refused.Error == 549 ? "set the variable in a statement of its own" : "declare the variable with the column's type";
                            placed.Add(new PlacedRefusal(clause, clause.StartOffset + clause.FragmentLength, new ModuleRefusal($"{Text(clause)} sets {refused.Why}, which SQL Server refuses (error {refused.Error})", remedy)));
                        }
                    }

                    break;
            }
        }

        return (placed, parsed);

        void Parsed(PlacedRefusal found) => parsed = parsed is { } before && before.Offset <= found.Offset ? before : found;
    }

    /// <summary>
    /// The refusal of a MERGE that takes one action twice for rows of one kind (10714), which the server finds as it parses, at the MERGE's end,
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
            return new PlacedRefusal(merge, merge.StartOffset + merge.FragmentLength, new ModuleRefusal($"the MERGE has {action} in two {when} clauses, which SQL Server refuses (error 10714)", "write each action once for each WHEN, with a CASE where its values differ"));
        }

        return null;
    }

    /// <summary>The refusal of a SET list that surely sets one column twice (264).</summary>
    private static ModuleRefusal Twice((AssignmentSetClause First, AssignmentSetClause Second, NameMatch Match) twice) =>
        new($"{Text(twice.First)} and {Text(twice.Second)} both set the column {Binder.WrittenColumn(twice.Second.Column)}, which SQL Server refuses (error 264)", "set each column once");

    /// <summary>
    /// The column's type, and whether the server accepts the variable beside it; with no type where the column's isn't known here
    /// (a temporary table when <paramref name="state"/> is null, a view, a table not of the project), and why.
    /// </summary>
    private (ScalarType? Column, Held? Held, UnknownShape? Why) Receiving(AssignmentSetClause set, DmlTarget written, FlowState? state)
    {
        var at = At(set);
        var variable = Resolved(set.Variable).Name;
        if (variableShapes.GetValueOrDefault(variable) is not ScalarShape { BuiltIn: { } type })
            return (null, null, Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {variable} is not modelled: its type is not one a column's is compared with.", at));
        var name = Binder.WrittenColumn(set.Column);
        var (column, collation) = ColumnReceiving(name, written, state);
        return column is null
            ? (null, null, Unsupported(IrUnknownReason.UnsupportedExpression, $"The value {Text(set)} gives {variable} is not modelled: the type of the column {name} is not known here.", at))
            : (column, Check(type, variable.Text, column, name, collation, model.DefaultCollation), null);
    }

    /// <summary>The type and collation of the column <paramref name="name"/> of the table written, where they are known.</summary>
    private (ScalarType? Type, Collated Collation) ColumnReceiving(string name, DmlTarget written, FlowState? state)
    {
        var unknown = new Collated(false, null);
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
                return ((column.Value.Shape as ScalarShape)?.BuiltIn, declared is null ? unknown : Collated.Declared(declared.Collation, unknown));
            case { Direct: { IsVariable: true } variable } when names.TableVariable(variable)?.Declaration is { } declaration:
                return Declared(declaration.Columns, name);
            case { Direct: null, Named: { } named } when binder.ResolveWritten(named) is [var only] && model.FindTableRedefinition(only) is null && model.FindTable(only) is { } table:
                return Declared(table.Columns, name);
            default:
                return (null, unknown);
        }

        // A permanent table's or a table variable's column takes the database's collation unless it is declared with another.
        (ScalarType? Type, Collated Collation) Declared(IEnumerable<Column> columns, string name) =>
            columns.FirstOrDefault(c => NameComparison.Folds(c.Name, name)) is { } column
                ? (SchemaRules.ResolveType(model, column.Type)?.Scalar, Collated.Declared(column.Collation, Collated.Database))
                : (null, unknown);
    }

    /// <summary>Whether a MERGE writes a temporary table, whose name is resolved only when the statement runs.</summary>
    private bool Temporary(TableReference target, WithCtesAndXmlNamespaces? with) =>
        DmlTarget.Of(target, null, with, collation).Direct is { IsTemporary: true };

    /// <summary>Every UPDATE and MERGE of a body, in the order they are written.</summary>
    private sealed class Writes : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Found { get; } = [];

        public override void Visit(UpdateStatement node) => Found.Add(node);

        public override void Visit(MergeStatement node) => Found.Add(node);
    }
}
