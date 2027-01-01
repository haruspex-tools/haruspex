using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What names mean in one project, for a reader of many of its bodies: it remembers what each name means, which <see cref="WrittenNames.In(TSqlFragment, DatabaseModel, NamePlace)"/>
/// finds again for each fragment.
/// </summary>
/// <param name="model">The project's model.</param>
public sealed class ModelNames(DatabaseModel model)
{
    private readonly NameResolver resolver = new(model);

    /// <summary>The names in <paramref name="fragment"/>.</summary>
    /// <param name="fragment">A body's statements, a query, or any other part of a definition.</param>
    /// <param name="place">Where it is written.</param>
    public WrittenNames In(TSqlFragment fragment, NamePlace place)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(place);
        return WrittenNames.In(fragment, resolver, model, place, StatementAccess.All);
    }

    /// <summary>
    /// Whether what a fragment does and names can't show may be SQL from a string, which may define a module again. Many of the server's own procedures run a string, <c>sp_prepexec</c> among them
    /// (observed), and no list has them all: so any may but those that are known to run none. A name that <c>sp_rename</c> gives may also be a module's.
    /// </summary>
    /// <param name="reason">Why it can't be shown.</param>
    /// <param name="what">What it is (<see cref="UnfollowedUse.What"/>).</param>
    public bool MayRunSql(UnfollowedReason reason, string what)
    {
        ArgumentNullException.ThrowIfNull(what);
        return reason switch
        {
            UnfollowedReason.DynamicSql or UnfollowedReason.ProcedureVariable => true,
            UnfollowedReason.RunsElsewhere => what.StartsWith("EXECUTE ", StringComparison.Ordinal),
            UnfollowedReason.SystemProcedure => SystemProcedures.Find(what, model.Names, inSys: false) is null && SystemProcedureNames.Find(what) is null or { Arguments: ArgumentNames.Renames },
            _ => false,
        };
    }

    /// <summary>What an object's name means, as a script writes it.</summary>
    /// <param name="parts">The name; without a schema, it is looked for in each.</param>
    public NameMeaning ObjectNamed(NameParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return resolver.Object(parts, SchemaSearch.Caller);
    }

    /// <summary>What a type's name means, as a script writes it.</summary>
    /// <param name="parts">The name; without a schema, it is looked for in each.</param>
    public NameMeaning TypeNamed(NameParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return resolver.Type(parts, SchemaSearch.Caller);
    }

    /// <summary>What isn't known of a call of a name that may be a system procedure's; null where it can't be one's.</summary>
    /// <param name="name">The name, with what it means.</param>
    public UnfollowedReason? SystemProcedure(WrittenName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !WrittenNamesFinder.MayBeSystems(name.Parts, name.Meaning, model.Names) ? null
            : SystemNames.May(name.Parts.Name, "sp_executesql") ? UnfollowedReason.DynamicSql
            : UnfollowedReason.SystemProcedure;
    }

    /// <summary>A name's parts, without its database where that is the variable a deployment gives this database's own name in; null for one without a last part.</summary>
    /// <param name="name">The name as written.</param>
    public NameParts? Written(SchemaObjectName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return resolver.Written(name);
    }

    /// <summary>Whether the name of a database surely is this one's: the variable that a deployment gives the name in.</summary>
    /// <param name="database">The name.</param>
    public bool IsThisDatabase(string database) => resolver.Here(new NameParts(null, database, "dbo", "any")).Database is null;

    /// <summary>
    /// What a synonym stands for, and the name it writes: without a schema, it is looked for in the synonym's and then in <c>dbo</c>. A name the server keeps is its own there too, as where a
    /// statement writes it (observed), and one of its views is under <c>sys</c> (<see cref="OfServer"/>).
    /// </summary>
    /// <param name="synonym">The synonym.</param>
    public WrittenName Target(Synonym synonym)
    {
        ArgumentNullException.ThrowIfNull(synonym);
        var parts = resolver.Here(new NameParts(Blank(synonym.For.Server), Blank(synonym.For.Database), Blank(synonym.For.Schema), synonym.For.Name));
        return UnderSys(new WrittenName(parts, NameUse.References, WriteOperations.None, WrittenNamesFinder.Used(parts, resolver.Object(parts, SchemaSearch.Within(synonym)), model.ServerNames), synonym.Span.Start, synonym.Span.Start));
    }

    /// <summary>
    /// A name that a statement reads, writes the rows of or runs, under <c>sys</c> where it surely is one of the server's compatibility views, which SQL Server lists there too: as written,
    /// <c>dbo.sysobjects</c> is also what a project's table of that name is called. Any other statement means the project's own, as a <c>TRUNCATE</c> does, and keeps the name.
    /// </summary>
    /// <param name="name">The name, with what it means.</param>
    public WrittenName OfServer(WrittenName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        const WriteOperations Rows = WriteOperations.Insert | WriteOperations.Update | WriteOperations.Delete;
        return name.Use is NameUse.Reads or NameUse.Executes || (name.Use == NameUse.Writes && (name.Operations & Rows) != 0) ? UnderSys(name) : name;
    }

    private WrittenName UnderSys(WrittenName name) =>
        name.Meaning.Kind is MeaningKind.System or MeaningKind.Elsewhere && name.Parts.Server is null
            && model.ServerNames.Taking(name.Parts.Schema, name.Parts.Name) is { IsSure: true, Kind: ServerNameKind.View }
            ? name with { Parts = name.Parts with { Schema = "sys" } }
            : name;

    /// <summary>The type and the XML schema collection that a declared type names; none for one of the server's own.</summary>
    /// <param name="type">The type, of a column, a parameter or a returned value.</param>
    /// <param name="at">Where it is declared.</param>
    public IEnumerable<WrittenName> Of(SqlType type, SourceLocation at)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(at);
        var search = SchemaSearch.Of(type);
        if (type.Collection is { } collection && !(collection.Schema is { } schema && SystemViews.IsSystemSchema(schema, model.Names)))
        {
            var named = new NameParts(null, null, collection.Schema, collection.Name);
            yield return new WrittenName(named, NameUse.References, WriteOperations.None, resolver.XmlSchemaCollection(named, search), at, at);
        }

        var parts = new NameParts(null, null, type.Schema, type.Name);
        if (type.Kind == SqlTypeKind.Named && !WrittenNamesFinder.IsSystemType(parts, model.Names))
            yield return new WrittenName(parts, NameUse.References, WriteOperations.None, resolver.Type(parts, search), at, at) { MayRun = true };
        foreach (var (own, meaning) in resolver.OwnNamesakes(type))
            yield return new WrittenName(own, NameUse.References, WriteOperations.None, meaning, at, at) { MayRun = true };
    }

    /// <summary>What an object's full name means.</summary>
    /// <param name="name">The name, of this database.</param>
    public NameMeaning Named(ObjectName name) => resolver.Object(new NameParts(null, null, name.Schema, name.Name), SchemaSearch.Caller);

    /// <summary>
    /// What a name that another database's code gives of a database or a server may mean here. A database that the code names by a variable may be this one, whatever this project calls
    /// by that variable.
    /// </summary>
    /// <param name="parts">The name.</param>
    public NameMeaning FromElsewhere(NameParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return resolver.Elsewhere(parts, declares: parts.Database is { } database && !IsVariable(database));
    }

    /// <summary>Whether a part of a name holds a SQLCMD variable, which the deployment gives.</summary>
    /// <param name="part">The part.</param>
    public static bool IsVariable(string part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return NameResolver.IsOpen(part);
    }

    /// <summary>What an assembly's name means.</summary>
    /// <param name="name">The name.</param>
    public NameMeaning Assembly(string name) => resolver.Assembly(name);

    private static string? Blank(string? part) => string.IsNullOrEmpty(part) ? null : part;
}
