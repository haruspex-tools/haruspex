using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server surely accepts what a table's computed columns, <c>CHECK</c>s and <c>DEFAULT</c>s say, as it creates the table: each is of the forms
/// <see cref="AcceptedExpressions"/> lists, over the columns that place may read (observed: <c>RefusedTableObservationTests</c>).
/// </summary>
/// <param name="types">The types of expressions.</param>
/// <param name="model">The project's model.</param>
/// <param name="binder">The binder of the table's own text.</param>
/// <param name="table">A table of the project, or a table type, table variable or table a function returns, whose expressions may draw from no sequence (11719).</param>
internal sealed class AcceptedDefinitions(OperandTypes types, DatabaseModel model, Binder binder, ITable table) : IExpressionPlace
{
    private readonly QueryScope row = QueryScope.OfRow(new BoundSource(null, table is Table permanent ? new TableTarget(permanent) : new RelationTarget(new TableVariable(table as DeclaredTable ?? ((TableType)table).As("@type"))), null, new NamedTableReference()), NameEnvironment.Empty);

    /// <summary>What may be read here: in a <c>CHECK</c> on a column that column alone, in a <c>DEFAULT</c> none, and elsewhere every column but a computed one.</summary>
    private Func<Column, bool> mayRead = _ => false;

    private AcceptedExpressions Expressions => field ??= new(types, model, binder, row, this);

    /// <summary>What may be refused, in a few words; null where the server surely accepts every expression of the table.</summary>
    public string? Doubt() => Doubts().Select(d => d.Where).FirstOrDefault();

    /// <summary>Each expression the server may refuse, and where it is in a few words.</summary>
    /// <param name="alone">
    /// Whether a <c>DEFAULT</c> of a column that takes none (1755, 1752) is asked only whether its own expression is accepted, so that the one refusal is told from the other.
    /// </param>
    public IEnumerable<(string Where, TSqlFragment? Expression)> Doubts(bool alone = false)
    {
        mayRead = c => !c.IsComputed;
        foreach (var column in table.Columns.Where(c => c.IsComputed))
        {
            if (column.ComputedExpression is not { } computed || !Expressions.IsAccepted(computed) || AcceptedExpressions.IsNull(computed) || !HasOneCollation(computed) || !AcceptedExpressions.NestsFewEnough(computed))
                yield return ($"the computed column {column.Name}", column.ComputedExpression);
        }

        foreach (var check in table.Checks)
        {
            mayRead = c => !c.IsComputed && (check.Column is null || model.Names.Compare(c.Name, check.Column) == NameMatch.Same) && IsChecked(c);
            if (!Expressions.IsAccepted(check.Expression) || !HasOneCollation(check.Expression) || !AcceptedExpressions.NestsFewEnough(check.Expression))
                yield return ("a CHECK", check.Expression);
        }

        mayRead = _ => false;
        foreach (var given in Defaults)
        {
            var isAccepted = alone && types.Of(table, table.Column(given.Column)) is { Type.Family: TypeFamily.RowVersion or TypeFamily.Vector } ? Expressions.IsAccepted(given.Expression) : IsAcceptedDefault(given);
            if (!isAccepted || !AcceptedExpressions.NestsFewEnough(given.Expression))
                yield return ($"the DEFAULT of {given.Column}", given.Expression);
        }
    }

    /// <inheritdoc/>
    public bool MayRead(ColumnReferenceExpression column, QueryScope scope, Resolution read) => Column(read) is { } own && mayRead(own) && MayName(own);

    /// <summary>None is: a table's definition may hold no subquery (1046).</summary>
    public bool IsAccepted(ScalarSubquery subquery, QueryScope scope, bool ofOneColumn) => false;

    /// <summary>Not one of these: a table's definition may hold no aggregate or ranking function, and any with an <c>OVER</c> is a doubt as it is.</summary>
    public bool? IsAccepted(FunctionCall call, AcceptedExpressions around) => null;

    /// <summary>Whether a <c>CHECK</c> may read a column: one of <c>text</c>, <c>ntext</c>, <c>image</c> or <c>vector</c> it may not, whatever it asks of it (1760).</summary>
    private bool IsChecked(Column column) => types.Of(table, column) is { Type.Family: not (TypeFamily.LargeObject or TypeFamily.Vector) };

    /// <summary>
    /// Whether an expression may name a column: in a table type, none of a CLR type, such as <c>hierarchyid</c>, whatever it
    /// asks of it (2785); in a table, any.
    /// </summary>
    private bool MayName(Column column) => table is Table || types.Of(table, column) is { Type.Family: not TypeFamily.Clr };

    private IReadOnlyList<ColumnDefault> Defaults => table switch
    {
        Table permanent => permanent.Defaults,
        TableType type => type.Defaults,
        _ => [.. table.Columns.SelectMany(c => c.Default is { } value ? [new ColumnDefault(c.Name, value)] : Array.Empty<ColumnDefault>())],
    };

    private bool IsAcceptedDefault(ColumnDefault given)
    {
        var value = given.Expression;
        while (value is ParenthesisExpression inner)
            value = inner.Expression;
        if (types.Of(table, table.Column(given.Column)) is not { Type: { } type } column || type.Family is TypeFamily.Vector or TypeFamily.Clr)
            return false;
        return value switch
        {
            NextValueForExpression { OverClause: null } next => table is Table && type.IsNumber && model.FindSequence(Syntax.SyntaxReader.Name(next.SequenceName)) is not null,

            // Taken only as the whole of a DEFAULT, of a uniqueidentifier (302, 206).
            FunctionCall { Parameters.Count: 0 } call when Typer.TypingOf(call)?.Function == ScalarFunctions.NewSequentialId => AcceptedExpressions.IsBare(call) && type.Family == TypeFamily.Uuid,
            _ => Expressions.IsAccepted(value) && AcceptedExpressions.Converts(Expressions.TypeOf(value), column),
        };
    }

    /// <summary>
    /// Whether every string column an expression reads has one collation: values of two that differ may not be compared, joined or
    /// given to a function together (468, 457, 451, 4191).
    /// </summary>
    private bool HasOneCollation(TSqlFragment? expression)
    {
        var read = new ColumnsRead();
        expression?.Accept(read);
        return read.Columns.Select(c => Column(binder.Resolve(c, row))).OfType<Column>().Where(c => types.Of(table, c) is { Type.IsString: true })
            .Select(c => c.Collation).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1;
    }

    /// <summary>The table's column a reference reads, or null.</summary>
    private Column? Column(Resolution read) => read switch
    {
        TableColumn { Column: var own } => own,
        RelationColumn { Relation: TableVariable, Ordinal: >= 0 and var ordinal } => table.Columns.ElementAtOrDefault(ordinal),
        _ => null,
    };

    /// <summary>The columns an expression names.</summary>
    private sealed class ColumnsRead : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Columns.Add(node);
    }
}
