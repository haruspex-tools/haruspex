using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The user-defined types a text names where SQL Server looks for them as it creates the module. A table the text creates and the columns of an
/// <c>EXECUTE</c>'s <c>RESULT SETS</c> aren't among them: the server looks for theirs when the statement runs.
/// </summary>
internal sealed class TypesWritten : TSqlFragmentVisitor
{
    /// <summary>Those of the variables and the table variables' columns.</summary>
    public List<SchemaObjectName> Declared { get; } = [];

    /// <summary>Those a <c>CAST</c>, a <c>CONVERT</c> or a <c>TRY_</c> form of either is to.</summary>
    public List<SchemaObjectName> Cast { get; } = [];

    public override void ExplicitVisit(CreateTableStatement node)
    {
    }

    public override void Visit(DeclareVariableElement node) => Add(Declared, node.DataType);

    public override void Visit(DeclareTableVariableBody node)
    {
        foreach (var column in node.Definition.ColumnDefinitions)
            Add(Declared, column.DataType);
    }

    public override void Visit(CastCall node) => Add(Cast, node.DataType);

    public override void Visit(TryCastCall node) => Add(Cast, node.DataType);

    public override void Visit(ConvertCall node) => Add(Cast, node.DataType);

    public override void Visit(TryConvertCall node) => Add(Cast, node.DataType);

    private static void Add(List<SchemaObjectName> to, DataTypeReference? type)
    {
        if (type is UserDataTypeReference { Name: { } name })
            to.Add(name);
    }
}
