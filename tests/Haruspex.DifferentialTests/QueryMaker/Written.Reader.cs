using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests.QueryMaker;

internal static partial class Written
{
    /// <exception cref="InvalidOperationException">The text holds something that isn't listed, or that the parser can't read whole.</exception>
    public static void Hold(string name, string schema, string procedure)
    {
        if (Outside(schema, procedure) is { } outside)
            throw new InvalidOperationException($"{name}: not a form the maker writes: {outside}.");
    }

    /// <summary>The first part of a schema's script or of a procedure that the maker doesn't write, or null when it writes them whole.</summary>
    public static string? Outside(string schema, string procedure)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(procedure);
        var called = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outside = new List<string>();
        foreach (var statement in Statements(schema, outside))
        {
            var reader = new Reader(statement is CreateProcedureStatement ? InCalled : InSchema, called, outside);
            if (!InSchema.Contains(statement.GetType().Name))
                reader.Out(statement);
            else if (statement is CreateProcedureStatement one)
                reader.ReadProcedure(one);
            else
                statement.Accept(reader);
            if (statement is CreateProcedureStatement { ProcedureReference.Name.BaseIdentifier.Value: var name })
                called.Add(name);
        }

        foreach (var statement in Statements(procedure, outside))
        {
            var reader = new Reader(InProcedure, called, outside);
            if (statement is CreateProcedureStatement one)
                reader.ReadProcedure(one);
            else
                reader.Out(statement);
        }

        return outside.FirstOrDefault();
    }

    private static List<TSqlStatement> Statements(string text, List<string> outside)
    {
        using var reader = new StringReader(text);
        if (new TSql170Parser(initialQuotedIdentifiers: true).Parse(reader, out var errors) is not TSqlScript script || errors.Count > 0)
        {
            outside.Add($"text the parser can't read, at line {(errors.Count > 0 ? errors[0].Line : 1)}");
            return [];
        }

        return [.. script.Batches.SelectMany(b => b.Statements)];
    }

    private sealed class Reader(HashSet<string> statements, HashSet<string> called, List<string> outside) : TSqlFragmentVisitor
    {
        // The types read where they stand: one met anywhere else isn't listed.
        private readonly HashSet<DataTypeReference> placed = [];

        public void Out(TSqlFragment node) => outside.Add($"{node.GetType().Name} at line {node.StartLine}");

        public void ReadProcedure(CreateProcedureStatement procedure)
        {
            if (procedure is { IsForReplication: true } or { MethodSpecifier: not null } or { Options.Count: > 0 })
                Out(procedure);
            foreach (var parameter in procedure.Parameters)
                parameter.Accept(this);
            procedure.StatementList?.Accept(this);
        }

        // Every node of the tree, each before the ones inside it.
        public override void Visit(TSqlFragment node)
        {
            if (!(node is TSqlStatement ? statements : Kinds).Contains(node.GetType().Name) || !IsListed(node))
                Out(node);
        }

        private bool IsListed(TSqlFragment node) => node switch
        {
            FunctionCall f => f.CallTarget is null && CalledFunctions.Contains(f.FunctionName.Value) && (f.ReturnType ?? []).All(t => Is(t, Returned)),
            GlobalFunctionTableReference f => Rowsets.Contains(f.Name.Value),
            GlobalVariableExpression g => Globals.Contains(g.Name),
            NamedTableReference t => t.SchemaObject is { ServerIdentifier: null, DatabaseIdentifier: null, SchemaIdentifier: null or { Value: "qm" } } && t.TableHints.Count == 0,
            AssignmentSetClause s => s.AssignmentKind == AssignmentKind.Equals,
            QualifiedJoin j => j.JoinHint == JoinHint.None,
            PredicateSetStatement s => s is { Options: SetOptions.NoCount, IsOn: true },
            ExecuteSpecification e => Runs(e),
            CastCall c => Is(c.DataType, CastTo),
            TryCastCall c => Is(c.DataType, CastTo),
            ConvertCall c => Is(c.DataType, CastTo),
            TryConvertCall c => Is(c.DataType, CastTo),
            ParseCall c => Is(c.DataType, CastTo),
            TryParseCall c => Is(c.DataType, CastTo),
            ProcedureParameter p => Is(p.DataType, OfParameter),
            DeclareVariableElement v => Is(v.DataType, OfVariable),
            ResultColumnDefinition c => Is(c.ColumnDefinition.DataType, c.Nullable switch { { Nullable: true } => OfResultNull, { Nullable: false } => OfResultNotNull, null => [] }),
            SchemaDeclarationItem c => Is(c.ColumnDefinition.DataType, OfOpenJson),
            ColumnDefinition c => c.DataType is null ? c.ComputedColumnExpression is not null : Is(c.DataType, OfColumn),
            DataTypeReference t => placed.Contains(t),
            _ => true,
        };

        private bool Is(DataTypeReference? type, HashSet<string> types)
        {
            if (type is not SqlDataTypeReference { Name: { Identifiers.Count: 1, BaseIdentifier.Value: var name } } || !types.Contains(name))
                return false;
            placed.Add(type);
            return true;
        }

        /// <summary>Whether it runs a procedure of the schema, a string or <c>sp_executesql</c>, and the string holds only what one may.</summary>
        private bool Runs(ExecuteSpecification run)
        {
            if (run is not { LinkedServer: null, ExecuteContext: null, Variable: null })
                return false;
            switch (run.ExecutableEntity)
            {
                case ExecutableStringList { Strings: [StringLiteral text], Parameters.Count: 0 }:
                    ReadString(text.Value);
                    return true;
                case ExecutableProcedureReference { AdHocDataSource: null, ProcedureReference.ProcedureReference.Name: { ServerIdentifier: null, DatabaseIdentifier: null } name } entity:
                    if (name is { SchemaIdentifier.Value: "qm" })
                        return called.Contains(name.BaseIdentifier.Value);
                    if (name is not { SchemaIdentifier: null, BaseIdentifier.Value: "sp_executesql" } || entity.Parameters is not [{ ParameterValue: StringLiteral statement }, ..])
                        return false;
                    ReadString(statement.Value);
                    if (entity.Parameters.Count == 1)
                        return true;
                    if (entity.Parameters[1].ParameterValue is not StringLiteral definitions)
                        return false;
                    // Parameters and nothing after them: the body is on a line of its own, where no comment in the definitions reaches it.
                    var read = outside.Count;
                    if (Statements($"CREATE PROCEDURE p {definitions.Value}\nAS RETURN;", outside) is not [CreateProcedureStatement { StatementList.Statements: [ReturnStatement] } parameters])
                        return outside.Count > read;
                    ReadProcedure(parameters);
                    return true;
                default:
                    return false;
            }
        }

        private void ReadString(string text)
        {
            var reader = new Reader(InString, called, outside);
            foreach (var statement in Statements(text, outside))
                statement.Accept(reader);
        }
    }
}
