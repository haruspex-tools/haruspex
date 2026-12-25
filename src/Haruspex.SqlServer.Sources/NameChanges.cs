using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The statements that may make an object of a name appear in a schema or take one away (<see cref="NameChange"/>), read by
/// <see cref="WeakeningStatements"/> wherever such a statement may run after the definitions: in a module's body and in a deployment
/// script.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which statements</b> (observed: NameChangeObservationTests). Every <c>DROP</c> of an object, a type or an XML schema collection
/// takes its name away. <c>CREATE TABLE</c>, <c>SELECT … INTO</c>, <c>CREATE SYNONYM</c>, <c>CREATE SEQUENCE</c>, <c>CREATE TYPE</c> and
/// <c>CREATE XML SCHEMA COLLECTION</c> make one, and so, in a deployment script, does a <c>CREATE</c> of a view, function or procedure,
/// which a body can't hold. <c>ALTER SCHEMA … TRANSFER</c> takes the name from one schema and makes it in another, and <c>sp_rename</c>
/// takes one name and makes another. A temporary table is no object of the database.
/// </para>
/// <para>
/// <b>A name without a schema</b> in a body is the executing user's default schema's, which the project can't say, so it is recorded
/// with none. In a deployment script it is <c>dbo</c>'s, the schema a database project deploys as, as everywhere else in its scripts.
/// </para>
/// <para>
/// <b><c>sp_rename</c></b> is followed when its name and new name are literals. A column's rename changes its table. An index's leaves
/// its key not known to be enforced, since a later disable may name it by its new name; so does the rename of a constraint, which the
/// pass after reading finds by its old name (<see cref="SchemaDeclarations.ToModel"/>). An argument that isn't a literal is not followed,
/// as dynamic SQL isn't.
/// </para>
/// </remarks>
internal static class NameChanges
{
    /// <summary>Records what <paramref name="statement"/> may do to a name, if anything.</summary>
    /// <param name="statement">A statement that may run after the definitions.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="caller">Whether a name without a schema is the caller's (in a body) rather than <c>dbo</c>'s.</param>
    /// <param name="deployment">Whether it is in a deployment script, where a view, function or procedure may be created.</param>
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    public static void Read(TSqlStatement statement, SourceLocation at, bool caller, bool deployment, RedefinitionTiming timing, SchemaDeclarations into)
    {
        into.NameChanges.AddRange(Of(statement, at, caller, deployment, timing));
        if (statement is ExecuteStatement execute && Renaming(execute) is { } renaming)
            ReadPart(renaming, at, caller, timing, into);
    }

    /// <summary>What <paramref name="statement"/> may do to a name, in the order it does it: none for a statement that does nothing to one.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="caller">Whether a name without a schema is the caller's rather than <c>dbo</c>'s.</param>
    /// <param name="modules">Whether a view, function or procedure it creates counts.</param>
    /// <param name="timing">When it runs, beside the definitions.</param>
    public static IReadOnlyList<NameChange> Of(TSqlStatement statement, SourceLocation at, bool caller, bool modules, RedefinitionTiming timing)
    {
        var changes = new List<NameChange>();
        void Add(NameSet space, SchemaObjectName name, bool appears, string what, ObjectName? from = null)
        {
            if (Permanent(name))
                changes.Add(new NameChange(space, Schema(name, caller), name.BaseIdentifier.Value, appears, what, at, from));
        }

        switch (statement)
        {
            case DropObjectsStatement drop:
                foreach (var dropped in drop.Objects)
                    Add(NameSet.Objects, dropped, appears: false, Keywords(drop));
                break;
            case DropTypeStatement drop:
                Add(NameSet.Types, drop.Name, appears: false, "DROP TYPE");
                break;
            case DropXmlSchemaCollectionStatement drop:
                Add(NameSet.XmlSchemaCollections, drop.Name, appears: false, "DROP XML SCHEMA COLLECTION");
                break;
            case CreateTableStatement create:
                Add(NameSet.Objects, create.SchemaObjectName, appears: true, "CREATE TABLE");
                break;
            case SelectStatement { Into: { } made }:
                Add(NameSet.Objects, made, appears: true, "SELECT … INTO");
                break;
            case CreateSynonymStatement synonym:
                Add(NameSet.Objects, synonym.Name, appears: true, "CREATE SYNONYM");
                break;
            case CreateSequenceStatement sequence:
                Add(NameSet.Objects, sequence.Name, appears: true, "CREATE SEQUENCE");
                break;
            case CreateTypeStatement type:
                Add(NameSet.Types, type.Name, appears: true, "CREATE TYPE");
                break;
            case CreateXmlSchemaCollectionStatement collection:
                Add(NameSet.XmlSchemaCollections, collection.Name, appears: true, "CREATE XML SCHEMA COLLECTION");
                break;
            case ViewStatementBody { } view when modules && view is not AlterViewStatement:
                Add(NameSet.Objects, view.SchemaObjectName, appears: true, view is CreateOrAlterViewStatement ? "CREATE OR ALTER VIEW" : "CREATE VIEW");
                break;
            case FunctionStatementBody function when modules && function is not AlterFunctionStatement:
                Add(NameSet.Objects, function.Name, appears: true, function is CreateOrAlterFunctionStatement ? "CREATE OR ALTER FUNCTION" : "CREATE FUNCTION");
                break;
            case ProcedureStatementBody procedure when modules && procedure is not AlterProcedureStatement:
                Add(NameSet.Objects, procedure.ProcedureReference.Name, appears: true, procedure is CreateOrAlterProcedureStatement ? "CREATE OR ALTER PROCEDURE" : "CREATE PROCEDURE");
                break;
            case AlterSchemaStatement transfer:
                var space = transfer.ObjectKind switch
                {
                    SecurityObjectKind.Type => NameSet.Types,
                    SecurityObjectKind.XmlSchemaCollection => NameSet.XmlSchemaCollections,
                    _ => NameSet.Objects,
                };
                Add(space, transfer.ObjectName, appears: false, "ALTER SCHEMA … TRANSFER");
                if (Permanent(transfer.ObjectName))
                {
                    changes.Add(new NameChange(
                        space, transfer.Name.Value, transfer.ObjectName.BaseIdentifier.Value, Appears: true, "ALTER SCHEMA … TRANSFER", at, From(transfer.ObjectName, caller),
                        FromAnySchema: caller && transfer.ObjectName.SchemaIdentifier is null));
                }

                break;
            case ExecuteStatement execute when Renaming(execute) is { Old: { Count: <= 2 } parts, New: var renamed, Kind: var kind } && (kind is null or "OBJECT" or "USERDATATYPE"):
                var set = kind == "USERDATATYPE" ? NameSet.Types : NameSet.Objects;
                var schema = parts.Count == 2 ? parts[0] : caller ? null : "dbo";
                changes.Add(new NameChange(set, schema, parts[^1], Appears: false, "sp_rename", at));
                changes.Add(new NameChange(set, schema, renamed, Appears: true, "sp_rename", at, new ObjectName(schema ?? "dbo", parts[^1]), FromAnySchema: schema is null));
                break;
        }

        return [.. changes.Select(change => change with { Timing = timing })];
    }

    /// <summary>
    /// What an <c>sp_rename</c> with literal arguments renames (see the remarks): the parts of the old name, the new one, and the kind it
    /// gives, in capitals; null for any other statement. Its parameters are <c>@objname</c>, <c>@newname</c> and <c>@objtype</c>, given in
    /// that order or by name.
    /// </summary>
    private static (List<string> Old, string New, string? Kind)? Renaming(ExecuteStatement execute)
    {
        if (execute.ExecuteSpecification?.ExecutableEntity is not ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called, Parameters: var parameters }
            || !called.BaseIdentifier.Value.Equals("sp_rename", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] names = ["@objname", "@newname", "@objtype"];
        var given = new string?[3];
        for (var i = 0; i < parameters.Count; i++)
        {
            var slot = parameters[i].Variable is { } named ? Array.FindIndex(names, n => n.Equals(named.Name, StringComparison.OrdinalIgnoreCase)) : i;
            if (slot is < 0 or > 2 || parameters[i].ParameterValue is not StringLiteral literal)
                return null;
            given[slot] = literal.Value;
        }

        return given[0] is { } old && given[1] is { } renamed && Parsed(old) is { } parts ? (parts, renamed, given[2]?.Trim().ToUpperInvariant()) : null;
    }

    /// <summary>The rename of a column or an index, which changes its table.</summary>
    private static void ReadPart((List<string> Old, string New, string? Kind) renaming, SourceLocation at, bool caller, RedefinitionTiming timing, SchemaDeclarations into)
    {
        var parts = renaming.Old;
        switch (renaming.Kind)
        {
            case "COLUMN" when parts.Count is 2 or 3:
                var table = new ObjectName(parts.Count == 3 ? parts[0] : "dbo", parts[^2]);
                into.TableChanges.TryAdd(table, new Redefinition(table, RedefiningStatement.AlterTable, at) { Timing = timing });
                if (parts.Count == 2 && caller)
                    into.AnySchemaTableChanges.Add(new Redefinition(table, RedefiningStatement.AlterTable, at) { Timing = timing });
                break;
            case "INDEX" when parts.Count is 2 or 3:
                into.KeyDisables.Add(new KeyDisable(new ObjectName(parts.Count == 3 ? parts[0] : "dbo", parts[^2]), parts.Count == 3 || !caller, parts[^1], at));
                break;
        }
    }

    /// <summary>
    /// The object a script's own <c>sp_rename</c> gives a new name, or changes a column or index of: its last name, since a schema may be
    /// left out; empty when it isn't written as a literal, so may be any; null for another statement.
    /// </summary>
    /// <param name="execute">The statement.</param>
    public static string? Renamed(ExecuteStatement execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        if (execute.ExecuteSpecification?.ExecutableEntity is not ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called } rename
            || !called.BaseIdentifier.Value.Equals("sp_rename", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var named = rename.Parameters.FirstOrDefault(p => p.Variable is null || p.Variable.Name.Equals("@objname", StringComparison.OrdinalIgnoreCase));
        var kind = rename.Parameters.FirstOrDefault(p => p.Variable is { } variable && variable.Name.Equals("@objtype", StringComparison.OrdinalIgnoreCase)) ?? rename.Parameters.ElementAtOrDefault(2);
        if (named?.ParameterValue is not StringLiteral { Value: var text } || Parsed(text) is not { } parts || kind?.ParameterValue is not (null or StringLiteral))
            return "";
        var isOfTable = (kind?.ParameterValue as StringLiteral)?.Value.Trim().ToUpperInvariant() is "COLUMN" or "INDEX" or "STATISTICS";
        return isOfTable && parts.Count > 1 ? parts[^2] : parts[^1];
    }

    /// <summary>The parts of a name written as a string, as the server reads one: one to three; null for one it can't read.</summary>
    private static List<string>? Parsed(string text)
    {
        var parsed = new TSql170Parser(initialQuotedIdentifiers: true).ParseSchemaObjectName(new StringReader(text), out var errors);
        if (errors.Count > 0 || parsed is null || parsed.ServerIdentifier is not null)
            return null;
        return [.. parsed.Identifiers.Select(i => i.Value)];
    }

    /// <summary>The schema a target names; for one written without, the caller's (null) in a body and <c>dbo</c> elsewhere.</summary>
    private static string? Schema(SchemaObjectName name, bool caller) => name.SchemaIdentifier?.Value ?? (caller ? null : "dbo");

    private static ObjectName From(SchemaObjectName name, bool caller) => new(Schema(name, caller) ?? "dbo", name.BaseIdentifier.Value);

    private static bool Permanent(SchemaObjectName name) => !name.BaseIdentifier.Value.StartsWith('#');

    /// <summary>A <c>DROP</c>'s first two words, as written: <c>DROP VIEW</c>, <c>DROP SEQUENCE</c>.</summary>
    private static string Keywords(TSqlStatement statement) =>
        string.Join(' ', statement.ScriptTokenStream.Skip(statement.FirstTokenIndex).Take(statement.LastTokenIndex - statement.FirstTokenIndex + 1)
            .Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.MultilineComment or TSqlTokenType.SingleLineComment))
            .Take(2).Select(t => t.Text.ToUpperInvariant()));
}
