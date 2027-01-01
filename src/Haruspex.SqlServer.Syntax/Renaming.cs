using System.Text;
using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// What a call of <c>sp_rename</c> or <c>sp_changeobjectowner</c> renames or moves, as far as its arguments say: the one reader of both,
/// wherever the call is.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every reading that fits.</b> Without a kind, <c>sp_rename 'dbo.plant.height', 'size'</c> renames whatever the name finds: an object
/// <c>height</c>, a type, a column of <c>dbo.plant</c> or an index of it. If it finds two, the procedure refuses the call (15248), so
/// each reading is counted and little is lost.
/// </para>
/// <para>
/// <b>A database's name</b> in the old name never rules a reading out, since the source may not say what the database is called.
/// </para>
/// <para>
/// <b>What can't rename is no call at all</b>: a name <c>PARSENAME</c> can't split (<see cref="ObjectNameText"/>), a kind that isn't one
/// (15249), a <c>NULL</c> name (15223) and an argument the procedure has no parameter for. <c>DATABASE</c> renames no object.
/// </para>
/// <para>
/// <b>The procedure's name and its parameters'</b> count wherever they may be the ones meant (<see cref="SystemNames"/>).
/// </para>
/// </remarks>
/// <param name="Statement">The procedure called.</param>
/// <param name="Parts">The old name's parts, as <see cref="ObjectNameText.Parts"/> gives them; null when it isn't written as a literal, so may be any.</param>
/// <param name="New">The new name, or for a change of owner the schema it moves to; null when it isn't written as a literal, so may be any.</param>
/// <param name="Kinds">What it may rename.</param>
public sealed record Renaming(RedefiningStatement Statement, EquatableArray<string?>? Parts, string? New, RenamedKinds Kinds)
{
    /// <summary>How many characters of <c>@objtype</c> the procedure reads, a <c>varchar(13)</c>.</summary>
    private const int KindLength = 13;

    private static readonly string[] RenameParameters = ["@objname", "@newname", "@objtype"];
    private static readonly string[] OwnerParameters = ["@objname", "@newowner"];

    /// <summary>The object or type it renames, by its schema, null when that is left out; null when it can rename none, or its name isn't known.</summary>
    public (string? Schema, string Name)? Whole =>
        (Kinds & (RenamedKinds.Listed | RenamedKinds.Type)) != 0 && Parts is { Count: <= 3 } and [.., { } name] ? (Parts.Count > 1 ? Parts[^2] : null, name) : null;

    /// <summary>The column or index it renames, with its table; null when it can rename none, or its name isn't known.</summary>
    public (string? Schema, string Table, string Name)? Part =>
        (Kinds & (RenamedKinds.Column | RenamedKinds.Index)) != 0 && Parts is [.., { } table, { } name] ? (Parts.Count > 2 ? Parts[^3] : null, table, name) : null;

    /// <summary>
    /// The SQLCMD variable in the last part of a column's or an index's name, <c>$(Column)</c> in <c>'dbo.$(Column)'</c>, whose value may hold the table's name too, as <c>stock.price</c>
    /// does. Null for any other name, and where the kind lets it rename an object, which such a name is taken for.
    /// </summary>
    /// <remarks>
    /// The schema is known only where two parts are written before the variable, since a name has at most four. One part may be the schema or the database, and text beside the variable,
    /// as in <c>'$(Table)price'</c>, says nothing sure of the table.
    /// </remarks>
    public (string? Schema, string Variable)? PartThrough =>
        (Kinds & (RenamedKinds.Listed | RenamedKinds.Type)) == 0 && Parts is { Count: <= 3 } and [.., { } name] && SqlcmdVariableReference.FirstIn(name) is { } variable
            ? (Parts.Count == 3 ? Parts[1] : null, variable)
            : null;

    /// <summary>What <paramref name="statement"/> renames: an <c>EXEC</c>, or an <c>INSERT … EXEC</c>, of either procedure; null for any other, and for a call that can rename nothing.</summary>
    /// <param name="statement">The statement.</param>
    public static Renaming? Of(TSqlStatement statement)
    {
        if (Called(statement) is not (var called, var parameters))
            return null;
        if (SystemNames.May(called.BaseIdentifier.Value, "sp_rename"))
        {
            return Arguments(parameters, RenameParameters) is [var old, var renamed, var kind] && Kind(kind) is var kinds and not RenamedKinds.None
                ? Read(RedefiningStatement.Rename, old, renamed, kinds) is { } rename && (rename.Parts is null || rename.Whole is not null || rename.Part is not null || rename.PartThrough is not null) ? rename : null
                : null;
        }

        // It refuses a name with a database (15001).
        return SystemNames.May(called.BaseIdentifier.Value, "sp_changeobjectowner")
            && Arguments(parameters, OwnerParameters) is [var moved, var owner]
            && Read(RedefiningStatement.ChangeOwner, moved, owner, RenamedKinds.Listed) is { Parts: null or { Count: <= 2 } } move
                ? move
                : null;
    }

    /// <summary>The procedure an <c>EXEC</c> or an <c>INSERT … EXEC</c> calls, with its arguments; null for any other statement, and where a variable names it.</summary>
    /// <param name="statement">The statement.</param>
    public static (SchemaObjectName Name, IList<ExecuteParameter> Parameters)? Called(TSqlStatement statement)
    {
        var call = statement switch
        {
            ExecuteStatement execute => execute.ExecuteSpecification,
            InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource source } => source.Execute,
            _ => null,
        };
        return call?.ExecutableEntity is ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } called, Parameters: var parameters } ? (called, parameters) : null;
    }

    private static Renaming? Read(RedefiningStatement statement, CallArgument old, CallArgument renamed, RenamedKinds kinds)
    {
        if (old.IsNull || renamed.IsNull)
            return null;
        var parts = old.Text is { } text ? ObjectNameText.Parts(text) : null;
        return old.Text is not null && parts is null ? null : new Renaming(statement, parts is null ? null : [.. parts], renamed.Text, kinds);
    }

    /// <summary>
    /// What an <c>@objtype</c> lets the call rename: each kind when it is left out, null or not a literal, or holds a SQLCMD variable, and none when it isn't one or is
    /// <c>DATABASE</c>. One with a character outside ASCII may be any: the server converts it to the parameter's <c>varchar</c>, which makes
    /// <c>COLUMN</c> of the word in full-width letters (observed: RenamedObjectObservationTests).
    /// </summary>
    private static RenamedKinds Kind(CallArgument kind) =>
        kind.Text is not { } text || SqlcmdVariableReference.IsIn(text) ? RenamedKinds.Any
        : text[..Math.Min(text.Length, KindLength)] is var read && !Ascii.IsValid(read) ? RenamedKinds.Any
        : read.TrimEnd(' ').ToUpperInvariant() switch
        {
            "COLUMN" => RenamedKinds.Column,
            // Observed: Sp_rename_of_statistics_renames_an_index.
            "INDEX" or "STATISTICS" => RenamedKinds.Index,
            "OBJECT" => RenamedKinds.Listed,
            "USERDATATYPE" => RenamedKinds.Type,
            _ => RenamedKinds.None,
        };

    /// <summary>Each parameter's argument, given in their order or by name, one not given as null; none when one is given that the procedure hasn't got, and none known when one's name may be several's.</summary>
    /// <param name="given">The arguments of the call.</param>
    /// <param name="names">The procedure's parameters, in their order.</param>
    public static CallArgument[] Arguments(IList<ExecuteParameter> given, string[] names)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(names);
        var arguments = Enumerable.Repeat(new CallArgument(null, true), names.Length).ToArray();
        for (var i = 0; i < given.Count; i++)
        {
            var place = i;
            if (given[i].Variable is { } named)
            {
                int[] places = [.. Enumerable.Range(0, names.Length).Where(p => SystemNames.May(named.Name, names[p]))];
                if (places.Length > 1)
                    return [.. names.Select(_ => new CallArgument(null, false))];
                place = places is [var only] ? only : -1;
            }

            if (place < 0 || place >= names.Length)
                return [];

            // A name without quotation marks, and one in double quotes, is passed as its text (observed: Sp_rename_reads_an_argument_without_quotation_marks).
            arguments[place] = given[i].ParameterValue switch
            {
                NullLiteral or DefaultLiteral or null => new CallArgument(null, true, given[i].ParameterValue),
                StringLiteral or IdentifierLiteral or IntegerLiteral => new CallArgument(((Literal)given[i].ParameterValue).Value, false, given[i].ParameterValue),
                _ => new CallArgument(null, false, given[i].ParameterValue),
            };
        }

        return arguments;
    }
}
