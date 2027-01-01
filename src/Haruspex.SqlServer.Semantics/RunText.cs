using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>SQL that a fragment runs from a string written in it, parsed (<see cref="WrittenNames.Texts"/>).</summary>
/// <param name="Statements">Its statements. Their places are in the file that holds the string.</param>
/// <param name="Database">The database it runs in, where the source names one; null for the one that the fragment is in.</param>
/// <param name="IsDoubted">Whether what it does may not be what is written (<see cref="NamePlace.IsDoubted"/>).</param>
public sealed record RunText(StatementList Statements, string? Database, bool IsDoubted)
{
    /// <summary>
    /// The modules that it defines in this database by a whole name, which whoever reads definitions can read. A name without a schema is of whoever runs it, and a number after one is of a body that no
    /// model holds.
    /// </summary>
    public IReadOnlyList<TSqlStatement> Definitions => Database is null && !IsDoubted ? [.. Statements.Statements.Where(IsWhole)] : [];

    /// <summary>Whether it only defines a module, which then has the batch to itself: what is in the module's body is the module's and not done by whoever runs the text.</summary>
    public bool IsDefinition => Statements.Statements is [var only] && Defines(only);

    /// <summary>Whether a statement defines a module.</summary>
    /// <param name="statement">The statement.</param>
    internal static bool Defines(TSqlStatement statement) => statement is ProcedureStatementBody or FunctionStatementBody or ViewStatementBody or TriggerStatementBody;

    /// <summary>Whether a statement defines a module and gives the whole of its name.</summary>
    /// <param name="statement">The statement.</param>
    internal static bool IsWhole(TSqlStatement statement) => statement switch
    {
        ProcedureStatementBody { ProcedureReference: { Name.SchemaIdentifier: not null, Number: null } } => true,
        FunctionStatementBody { Name.SchemaIdentifier: not null } => true,
        ViewStatementBody { SchemaObjectName.SchemaIdentifier: not null } => true,
        TriggerStatementBody { TriggerObject: { TriggerScope: TriggerScope.Normal, Name.SchemaIdentifier: not null } } => true,
        TriggerStatementBody { TriggerObject.TriggerScope: TriggerScope.Database or TriggerScope.AllServer } => true,
        _ => false,
    };
}
