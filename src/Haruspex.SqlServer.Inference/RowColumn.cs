using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>A result column before it is shaped into a rowset or JSON.</summary>
/// <param name="Origin">
/// The table column it is, unchanged, when it is one (a bare column reference without COLLATE, or a column of
/// <c>SELECT *</c>): what a view's keys are found from.
/// </param>
/// <param name="Expression">
/// The select-list expression it was read from, when there is one: a set operation types an integer literal by its digits.
/// </param>
internal sealed record RowColumn(string? Name, Value Value, SourceLocation At, TableColumn? Origin = null, ScalarExpression? Expression = null)
{
    /// <summary>The table columns its value is read from (<c>Typer.Reads.cs</c>), which the IR writes as the field's <c>from</c>.</summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>
    /// The database's description of the one column it is, unchanged (<c>Typer.Descriptions.cs</c>); null when it has none or is
    /// anything else, which the IR writes as the field's <c>description</c>.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Whether its value is JSON the server never folds to a constant (<c>Typer.Folding.cs</c>), which makes a UNION over it
    /// text in every row.
    /// </summary>
    public bool JsonNeverFolded { get; init; }

    /// <summary>Whether every string it reads is known to be of the database's collation (<c>Typer.PlainCollation</c>); false where nothing asked.</summary>
    public bool HasPlainCollation { get; init; }

    /// <summary>
    /// The type SQL Server gives it, where its shape doesn't say and it is a column a statement sends
    /// (<see cref="ReadScope.Sent"/>); null where that isn't known exactly, or nothing asked.
    /// </summary>
    public OperandType? Operand { get; init; }

    /// <summary>Whether SQL Server may fold it to a constant NULL (<c>Typer.ConstantNulls.cs</c>); true where nothing asked.</summary>
    public bool MayBeConstantNull { get; init; } = true;

    /// <summary>Whether nothing gives it a type, so that a query over it reads a NULL of its own; true where nothing asked.</summary>
    public bool IsUntyped { get; init; } = true;

    /// <summary>Whether it is only NULL, which has no type, so that a query over it reads the NULL literal (<c>Typer.NullColumns.cs</c>).</summary>
    public bool IsNullLiteral { get; init; }

    /// <summary>For a set operation's column, what it counts where the same operation goes on outside its parentheses; null for any other.</summary>
    public RunOperands? InRun { get; init; }

    /// <summary>What is known of its every value.</summary>
    public SentContent Content { get; init; }

    /// <summary>The width of a character of its string, by its collation (<c>Typer.CharacterWidths.cs</c>).</summary>
    public CharacterWidths Widths { get; init; } = CharacterWidths.Unknown;

    /// <summary>
    /// What it reads when it is a bare column reference (<see cref="Binder.Reference"/>) or a column of a star, as
    /// binding resolves it; null for any other expression. <c>FOR JSON AUTO</c> nests a bare column under the source it reads,
    /// and an expression that never becomes a column where it stands (<c>Typer.ForJsonAuto.cs</c>).
    /// </summary>
    public Resolution? Bare { get; init; }

    /// <summary>
    /// Whether its expression is of a form observed never to become a column when the query compiles, so that
    /// <c>FOR JSON AUTO</c> over more than one table places it where it stands (<c>Typer.NeverBecomesAColumn</c>).
    /// </summary>
    public bool StaysAnExpression { get; init; }

    /// <summary>
    /// For a column without a name, what makes it so, for messages: its expression's text (<c>count(*)</c>), or null when it has
    /// a name or none was written. A set operation keeps its first query's, whose names it takes (decision 0159).
    /// </summary>
    public string? Unnamed { get; init; }

    /// <summary>
    /// Whether SQL Server names it after a column the model doesn't record, so that its name is not known though it has one:
    /// <c>$ROWGUID</c>, and <c>$IDENTITY</c> of anything but a table (<see cref="Binder.ColumnName(SelectScalarExpression, QueryScope)"/>).
    /// A set operation keeps its first query's.
    /// </summary>
    public bool NameNotKnown { get; init; }
}
