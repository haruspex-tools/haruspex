using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because a value is of a type it doesn't convert, where it converts one without being asked
/// (<see cref="ImplicitConversion"/>): what a variable, a column, a parameter or a <c>RETURN</c> takes, <c>ISNULL</c>'s second argument, and values that
/// meet in one column or one <c>CASE</c>. Nothing is said where a type isn't known exactly, nor at a level it wasn't observed at (docs/decisions/0234).
/// </summary>
/// <remarks>
/// What one expression holds is found at its node (<see cref="Check"/>). What a statement pairs, a value with a column of the table it writes, is given
/// by <see cref="ExpressionsAtCreate"/>, which binds both.
/// </remarks>
/// <param name="types">The types of expressions.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
/// <param name="returns">What a <c>RETURN</c> gives: a scalar function's type, a procedure's int; null where it gives nothing.</param>
internal sealed class ConversionRefusals(OperandTypes types, Binder binder, int? level, OperandType? returns) : ICreateCheck
{
    private static readonly OperandType Whole = new(ScalarType.Of(BuiltInType.Int), true);

    private static readonly OperandType Percent = new(ScalarType.Of(BuiltInType.Float), true);

    private readonly bool observed = ModuleRefusal.ObservedAt(level);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        switch (node)
        {
            case SetVariableStatement { Expression: { } value, Identifier: null, Variable: { } variable } set:
                Taken(set, Text(set), Assigned(set.AssignmentKind, scope.TypeOf(variable), scope.TypeOf(value), variable, value, set), scope.TypeOf(variable), found);
                break;
            case SelectSetVariable { Variable: { } variable } set:
                Taken(set, Text(set), Assigned(set.AssignmentKind, scope.TypeOf(variable), scope.TypeOf(set.Expression), variable, set.Expression, set), scope.TypeOf(variable), found);
                break;
            case DeclareVariableElement { Value: { } value } declared:
                Taken(declared, Text(declared), scope.TypeOf(value), scope.TypeOfDeclared(declared), found);
                break;
            case ReturnStatement { Expression: { } value } given:
                Taken(given, Text(given), scope.TypeOf(value), returns, found);
                break;

            case CoalesceExpression coalesce:
                Meeting(coalesce, coalesce.Expressions);
                break;
            case SearchedCaseExpression searched:
                Meeting(searched, [.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression]);
                break;
            case SimpleCaseExpression simple:
                Meeting(simple, [.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression]);
                break;
            case IIfCall iif:
                Meeting(iif, [iif.ThenExpression, iif.ElseExpression]);
                break;
            case FunctionCall call when Typer.TypingOf(call)?.Function is { } function:
                if (function == ScalarFunctions.IsNull && call.Parameters is [var first, var second])
                    Taken(call, Text(call), scope.TypeOf(second), scope.TypeOf(first), found);
                else if (function == ScalarFunctions.Choose && call.Parameters.Count > 1)
                    Chosen(call, scope, found);
                break;
            case FunctionCall call when types.Called(call) is { } function:
                Arguments(call, function, call.Parameters, scope, found);
                break;
        }

        void Meeting(ScalarExpression whole, IEnumerable<ScalarExpression?> values) =>
            Meet(whole, End(whole), Text(whole), [.. values.OfType<ScalarExpression>().Select(scope.TypeOf)], found);
    }

    /// <summary>
    /// Adds what a <c>CHOOSE</c> is refused for: an index of a CLR type, or values that can't take one type. An index of any other type is an argument, which
    /// <see cref="ArgumentRefusals"/> checks.
    /// </summary>
    private void Chosen(FunctionCall call, CreateScope scope, List<PlacedRefusal> found)
    {
        if (scope.TypeOf(call.Parameters[0]) is not { Type.Family: TypeFamily.Clr } given || !Taken(call, $"the index of {Text(call)}", given, Whole, found))
            Meet(call, End(call), Text(call), [.. call.Parameters.Skip(1).Select(scope.TypeOf)], found);
    }

    /// <summary>What an assignment stores: the value, or what a compound operator makes of it with what it assigns.</summary>
    /// <param name="kind">The assignment.</param>
    /// <param name="assigned">The type of what is assigned.</param>
    /// <param name="value">The value's type.</param>
    /// <param name="to">What is assigned.</param>
    /// <param name="expression">The value.</param>
    /// <param name="at">The assignment.</param>
    public static OperandType? Assigned(AssignmentKind kind, OperandType? assigned, OperandType? value, ScalarExpression to, ScalarExpression expression, TSqlFragment at) =>
        kind == AssignmentKind.Equals ? value : Typer.Compound(kind, to, expression, at) is { } operation ? OperandTypes.Result(operation.BinaryExpressionType, assigned, value) : null;

    /// <summary>Adds the refusal of a <c>TOP … PERCENT</c> whose value doesn't convert to a <c>float</c>.</summary>
    /// <param name="top">The clause.</param>
    /// <param name="type">Its value's type.</param>
    /// <param name="found">What is found so far.</param>
    public void Percentage(TopRowFilter top, OperandType? type, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(top);
        if (top.Percent)
            Taken(top.Expression, $"TOP {Text(top.Expression)} PERCENT", type, Percent, found, offset: ClauseRefusals.After(top.Expression));
    }

    /// <summary>Adds the refusal of a call to <paramref name="function"/> for the first argument its parameter can't take; nothing for a call of another number of them (313, 8144).</summary>
    public void Arguments(TSqlFragment call, Function function, IList<ScalarExpression> arguments, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (arguments.Count != function.Parameters.Count)
            return;
        for (var i = 0; i < arguments.Count; i++)
        {
            var parameter = function.Parameters[i];
            if (Taken(call, $"{function.Name}'s argument {Text(arguments[i])} for {parameter.Name}", scope.TypeOf(arguments[i]), types.Of(parameter.Type), found))
                return;
        }
    }

    /// <summary>Adds the refusal of the first parameter's default that its type can't take.</summary>
    /// <param name="parameters">A module's parameters.</param>
    /// <param name="found">What is found so far.</param>
    public void Defaults(IReadOnlyList<Parameter> parameters, List<PlacedRefusal> found)
    {
        var scope = QueryScope.Empty(null, NameEnvironment.Empty);
        foreach (var parameter in parameters)
        {
            if (parameter.Default is { } value)
                Taken(value, $"the default of {parameter.Name}", types.Of(value, scope, binder), types.Of(parameter.Type), found);
        }
    }

    /// <summary>
    /// Adds the refusal of the first value a write gives a column that can't take it, as the write stores them. Nothing is said where the columns
    /// aren't all known, or aren't as many as the values: the server refuses that first (207, 120, 213). A column that can't be written, or is
    /// named again, ends the list, with an error of its own (271, 272, 273, 1077, 8102, 264).
    /// </summary>
    /// <param name="values">What gives the values, which places the refusal.</param>
    /// <param name="given">Their types, in order, or null where they aren't known.</param>
    /// <param name="written">The columns it stores them in (<see cref="WrittenColumns"/>), or null where they aren't known.</param>
    /// <param name="columns">The columns named, or none.</param>
    /// <param name="source">What the values are of, such as <c>the INSERT's value</c>.</param>
    /// <param name="storedBy">The write, or null for an <c>OUTPUT INTO</c>, which comes after it.</param>
    /// <param name="found">What is found so far.</param>
    public void Stored(TSqlFragment values, IReadOnlyList<OperandType?>? given, IReadOnlyList<StoredColumn>? written, IList<ColumnReferenceExpression> columns, string source, DataModificationSpecification? storedBy, List<PlacedRefusal> found)
    {
        if (given is null || written is null || written.Count != given.Count)
            return;
        var stored = Storable(written, DmlEvents.Insert).TakeWhile(c => !c.Column.IsIdentity || c.Table is not DeclaredTable).Zip(given).ToList();
        for (var i = 0; i < stored.Count; i++)
        {
            // Placed where the list names the column, so that one named again later (264, Walker.RefusalsAtCreate) comes after it.
            var ((column, value), offset) = (stored[i], End(i < columns.Count ? columns[i] : values));
            if (Taken(values, $"{source} for {column.Name}", value, types.Of(column.Table, column.Column), found, storedBy, offset))
                return;
        }
    }

    /// <summary>Adds the refusal of the first of an UPDATE's or a MERGE's <c>SET</c> clauses whose column can't take its value, as an INSERT's columns are gone through.</summary>
    /// <param name="clauses">The clauses.</param>
    /// <param name="written">The columns the clauses with both a column and a value set (<see cref="WrittenColumns"/>), or null where they aren't known.</param>
    /// <param name="scope">Where the values are read.</param>
    /// <param name="storedBy">The write.</param>
    /// <param name="found">What is found so far.</param>
    public void Stored(IEnumerable<SetClause> clauses, IReadOnlyList<StoredColumn>? written, CreateScope scope, DataModificationSpecification storedBy, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (written is null)
            return;
        foreach (var (column, clause) in Storable(written, DmlEvents.Update).TakeWhile(c => !c.Column.IsIdentity).Zip(Setting(clauses)))
        {
            var target = types.Of(column.Table, column.Column);
            if (Taken(clause, Text(clause), Assigned(clause.AssignmentKind, target, scope.TypeOf(clause.NewValue), clause.Column, clause.NewValue, clause), target, found, storedBy))
                return;
        }
    }

    /// <summary>The clauses of a <c>SET</c> that store a value in a column.</summary>
    /// <param name="clauses">The clauses.</param>
    public static IReadOnlyList<AssignmentSetClause> Setting(IEnumerable<SetClause> clauses) => [.. clauses.OfType<AssignmentSetClause>().Where(c => c is { Column: not null, NewValue: not null })];

    /// <summary>Adds the refusal of a <c>SET</c> clause that sets a variable alone.</summary>
    /// <param name="clause">The clause.</param>
    /// <param name="scope">Where its value is read.</param>
    /// <param name="storedBy">The MERGE, which sets its variables as it stores its values; null for an UPDATE, which does as it binds each clause.</param>
    /// <param name="found">What is found so far.</param>
    public void Variable(AssignmentSetClause clause, CreateScope scope, DataModificationSpecification? storedBy, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(clause);
        ArgumentNullException.ThrowIfNull(scope);
        if (clause is { Variable: { } variable, Column: null, NewValue: { } value })
            Taken(clause, Text(clause), Assigned(clause.AssignmentKind, scope.TypeOf(variable), scope.TypeOf(value), variable, value, clause), scope.TypeOf(variable), found, storedBy);
    }

    /// <summary>Adds the refusal of a table's <c>DEFAULT</c> whose column can't take it.</summary>
    /// <param name="column">The column.</param>
    /// <param name="table">The table.</param>
    /// <param name="value">The default.</param>
    /// <param name="scope">Where it is read.</param>
    /// <param name="found">What is found so far.</param>
    public void Default(Column? column, ITable table, ScalarExpression value, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (column is not null)
            Taken(value, $"the default of {column.Name}", scope.TypeOf(value), types.Of(table, column), found);
    }

    /// <summary>
    /// Adds the refusal of rows or queries that meet in columns, for the first column whose values can't take one type.
    /// </summary>
    /// <param name="at">The set operation or <c>VALUES</c> list.</param>
    /// <param name="offset">Where they are checked: after the last of them.</param>
    /// <param name="rows">Each row's or query's types; nothing is said where they differ in number, which has an error of its own.</param>
    /// <param name="source">What they are of, such as <c>UNION ALL</c>.</param>
    /// <param name="found">What is found so far.</param>
    public void Meeting(TSqlFragment at, int offset, IReadOnlyList<IReadOnlyList<OperandType?>>? rows, string source, List<PlacedRefusal> found)
    {
        if (rows is not { Count: > 1 } || rows.Any(r => r.Count != rows[0].Count))
            return;
        for (var i = 0; i < rows[0].Count; i++)
        {
            if (Meet(at, offset, $"column {i + 1} of its {source}", [.. rows.Select(r => r[i])], found))
                return;
        }
    }

    private bool Meet(TSqlFragment at, int offset, string what, IReadOnlyList<OperandType?> values, List<PlacedRefusal> found)
    {
        if (!observed || ImplicitConversion.Refused(values) is not { } refused)
            return false;
        found.Add(new PlacedRefusal(at, offset, Why(what, refused, "convert its values to one type")));
        return true;
    }

    private bool Taken(TSqlFragment at, string what, OperandType? value, OperandType? target, List<PlacedRefusal> found, DataModificationSpecification? storedBy = null, int? offset = null)
    {
        if (!observed || ImplicitConversion.Refused(value, target) is not { } refused)
            return false;
        var remedy = refused.Error == 257 ? $"convert the value to {refused.To.Text} with CAST or CONVERT" : $"give it a value of a type that converts to {refused.To.Text}";
        found.Add(new PlacedRefusal(at, offset ?? End(at), Why(what, refused, remedy)) { StoredBy = storedBy });
        return true;
    }

    /// <summary>Why a conversion is refused.</summary>
    /// <param name="what">What converts it.</param>
    /// <param name="refused">The conversion.</param>
    /// <param name="remedy">What to write instead.</param>
    internal static ModuleRefusal Why(string what, ImplicitConversion refused, string remedy) =>
        new($"{what} converts {refused.From.Text} to {refused.To.Text} implicitly, which SQL Server refuses (error {refused.Error})", remedy);

    /// <summary>The columns up to the first the server refuses to write, or that it writes again.</summary>
    private IEnumerable<StoredColumn> Storable(IReadOnlyList<StoredColumn> columns, DmlEvents write)
    {
        var again = StoredColumn.Twice(columns, write)?.Second ?? columns.Count;
        return columns.Take(again).TakeWhile(c => !c.Column.IsComputed && types.Of(c.Column.Type)?.Type?.Type != BuiltInType.Timestamp);
    }

    private static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    private static string Text(TSqlFragment fragment) => FragmentText.OneLine(fragment).TrimEnd(';');
}
