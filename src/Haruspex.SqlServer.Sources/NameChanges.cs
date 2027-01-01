using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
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
/// which a body can't hold. <c>ALTER SCHEMA … TRANSFER</c> and <c>sp_changeobjectowner</c> take the name from one schema and make it in
/// another, and <c>sp_rename</c> takes one name and makes another. <c>sp_addtype</c> makes a type, and <c>sp_droptype</c> drops one. A temporary table is no object of the database.
/// </para>
/// <para>
/// <b>A name without a schema</b> in a body is the executing user's default schema's, which the project can't say, so it is recorded
/// with none. In a deployment script it is <c>dbo</c>'s, the schema a database project deploys as, as everywhere else in its scripts.
/// </para>
/// <para>
/// <b><c>sp_rename</c></b> is read by <see cref="Renaming"/>, which gives every reading its arguments allow. A column's rename changes its
/// table (<see cref="ColumnRename"/>). An index's leaves its key not known to be enforced, since a later disable may name it by its new
/// name; so does the rename of a constraint, which the pass after reading finds by its old name (<see cref="SchemaDeclarations.ToModel"/>).
/// A name that isn't a literal may be any. In a body or a query file an old name that isn't one is not followed, as dynamic SQL isn't.
/// </para>
/// </remarks>
internal static class NameChanges
{
    private static readonly string[] AddTypeParameters = ["@typename", "@phystype", "@nulltype", "@owner"];

    private static readonly string[] DropTypeParameters = ["@typename"];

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
        ReadPart(statement, at, caller, timing, into);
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
        void Add(NameSet space, SchemaObjectName name, bool appears, string what, ObjectName? from = null, bool fromAnySchema = false, RedefiningStatement? move = null)
        {
            if (Permanent(name))
                changes.Add(new NameChange(space, Schema(name, caller), name.BaseIdentifier.Value, appears, what, at, from, fromAnySchema) { Move = move });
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
                // What it stands for comes with it as an object that is moved does: a write through the name fires that object's triggers.
                Add(NameSet.Objects, synonym.Name, appears: true, "CREATE SYNONYM", SyntaxReader.Name(synonym.ForName), synonym.ForName.SchemaIdentifier is null);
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
                changes = [.. changes.Select(c => c with { IsUnfollowed = true })];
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
                Add(space, transfer.ObjectName, appears: false, "ALTER SCHEMA … TRANSFER", move: RedefiningStatement.Transfer);
                if (Permanent(transfer.ObjectName))
                {
                    var from = From(transfer.ObjectName, caller);
                    var isOfAny = caller && transfer.ObjectName.SchemaIdentifier is null;
                    changes.Add(new NameChange(space, transfer.Name.Value, from.Name, Appears: true, "ALTER SCHEMA … TRANSFER", at, from, isOfAny) { Move = RedefiningStatement.Transfer });
                }

                break;
        }

        // An old name that isn't a literal may be of any object. In a script or a deployment script, which runs with the definitions, it
        // counts as one of each; in code that runs at any time it isn't followed, as SQL built at run time isn't.
        if (Renaming.Of(statement) is { } renaming && (renaming.Whole is not null || (renaming.Parts is null && timing != RedefinitionTiming.AnyTime)))
        {
            var old = renaming.Whole?.Name;
            var schema = old is null ? null : renaming.Whole?.Schema ?? (caller ? null : "dbo");
            var isOwner = renaming.Statement == RedefiningStatement.ChangeOwner;
            var what = isOwner ? "sp_changeobjectowner" : "sp_rename";
            ObjectName? from = old is null ? null : new ObjectName(schema ?? "dbo", old);
            foreach (var set in Sets(renaming.Kinds))
            {
                changes.Add(new NameChange(set, schema, old, Appears: false, what, at) { Move = renaming.Statement });
                changes.Add(new NameChange(set, isOwner ? renaming.New : schema, isOwner ? old : renaming.New, Appears: true, what, at, from, FromAnySchema: schema is null) { Move = renaming.Statement });
            }
        }

        // One that isn't a literal is as an old name is.
        if (TypeCall(statement) is var (typeName, appears) && (typeName is not null || timing != RedefinitionTiming.AnyTime))
            changes.Add(new NameChange(NameSet.Types, "dbo", typeName, appears, appears ? "sp_addtype" : "sp_droptype", at));

        return [.. changes.Select(change => change with { Timing = timing })];
    }

    /// <summary>
    /// The type <paramref name="statement"/> makes with <c>sp_addtype</c>, or drops with <c>sp_droptype</c>, null where it isn't written as a literal; null for any other statement.
    /// Either is of <c>dbo</c>'s type, whoever runs it, and takes the name whole: <c>'dbo.code'</c> is <c>[dbo.code]</c>
    /// (observed: Sp_addtype_makes_a_type_of_dbos_and_takes_its_name_whole, Sp_droptype_drops_dbos_type_of_the_whole_name_that_nothing_uses).
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static (string? Name, bool Appears)? TypeCall(TSqlStatement statement)
    {
        if (Renaming.Called(statement) is not var (called, parameters))
            return null;
        var name = called.BaseIdentifier.Value;
        return SystemNames.May(name, "sp_addtype") && Renaming.Arguments(parameters, AddTypeParameters) is [{ IsNull: false } added, ..] ? (added.Text, true)
            : SystemNames.May(name, "sp_droptype") && Renaming.Arguments(parameters, DropTypeParameters) is [{ IsNull: false } dropped] ? (dropped.Text, false)
            : null;
    }

    /// <summary>The sets of names a rename of <paramref name="kinds"/> may change.</summary>
    private static IEnumerable<NameSet> Sets(RenamedKinds kinds)
    {
        if (kinds.HasFlag(RenamedKinds.Listed))
            yield return NameSet.Objects;
        if (kinds.HasFlag(RenamedKinds.Type))
            yield return NameSet.Types;
    }

    /// <summary>Records the rename of a column or an index, which changes its table, if that is what <paramref name="statement"/> may be.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where it is.</param>
    /// <param name="caller">Whether a name without a schema is the caller's rather than <c>dbo</c>'s.</param>
    /// <param name="timing">When it runs, beside the definitions.</param>
    /// <param name="into">What the source declares, which this adds to.</param>
    public static void ReadPart(TSqlStatement statement, SourceLocation at, bool caller, RedefinitionTiming timing, SchemaDeclarations into)
    {
        if (Renaming.Of(statement) is not { } renaming)
            return;

        // Any table's, where the name isn't a literal (as in Of).
        if (renaming.Parts is null && timing != RedefinitionTiming.AnyTime)
        {
            var any = new Redefinition(new ObjectName("dbo", ""), renaming.Statement, at) { Timing = timing, IsOfAny = true };
            if (renaming.Kinds.HasFlag(RenamedKinds.Column))
                into.ColumnRenames.Add(new ColumnRename(null, false, "", IsColumn: true, any));
            if (renaming.Kinds.HasFlag(RenamedKinds.Index))
                into.KeyDisables.Add(new KeyDisable(null, false, null, at));
        }

        // One variable for the table's name and the column's: any table's, and any of its columns or keys (observed: One_variable_may_hold_the_table_s_name_and_the_column_s).
        if (renaming.PartThrough is { } through)
        {
            var table = new ObjectName(through.Schema ?? WrittenName.AnySchema, through.Variable);
            if (renaming.Kinds.HasFlag(RenamedKinds.Column))
                into.ColumnRenames.Add(new ColumnRename(table, true, through.Variable, IsColumn: true, new Redefinition(table, renaming.Statement, at) { Timing = timing }));
            if (renaming.Kinds.HasFlag(RenamedKinds.Index))
                into.KeyDisables.Add(new KeyDisable(table, true, null, at));
        }

        if (renaming.Part is not { } part)
            return;
        var named = new ObjectName(part.Schema ?? "dbo", part.Table);
        var isQualified = part.Schema is not null || !caller;
        if (renaming.Kinds.HasFlag(RenamedKinds.Column))
            into.ColumnRenames.Add(new ColumnRename(named, isQualified, part.Name, renaming.Kinds == RenamedKinds.Column, new Redefinition(named, renaming.Statement, at) { Timing = timing }));
        if (renaming.Kinds.HasFlag(RenamedKinds.Index))
            into.KeyDisables.Add(new KeyDisable(named, isQualified, part.Name, at));
    }

    /// <summary>
    /// The objects a statement gives a new name or another owner, or may change a column or index of, each by its last name, since a schema
    /// may be left out; an empty name when it isn't written as a literal, so may be any; none for another statement.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static IEnumerable<string> Renamed(TSqlStatement statement)
    {
        if (Renaming.Of(statement) is not { } renaming)
            return [];
        return renaming.Parts is null ? [""] : new[] { renaming.Whole?.Name, renaming.Part?.Table, renaming.PartThrough?.Variable }.OfType<string>();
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
