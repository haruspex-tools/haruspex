using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Every name a fragment writes of an object, a type, a sequence, an XML schema collection, an assembly, a trigger, a temporary table or a cursor: what is done to
/// it, what it means, and whether that is sure. Nothing is dropped: what can't be followed, and what isn't known to be a name, is in <see cref="Unfollowed"/>.
/// </summary>
/// <remarks>
/// <see cref="Binder"/> stops at what it can't model, and <see cref="DefinitionReads"/> at the first name it can't prove, so neither can say what a fragment depends
/// on. This reads a statement by the closed list <see cref="StatementAccess"/>, and a name no rule of it takes is unfollowed too.
/// </remarks>
/// <param name="Names">The names, in the order they are met.</param>
/// <param name="Unfollowed">What the names can't show, in the order it is met.</param>
public sealed record WrittenNames(EquatableArray<WrittenName> Names, EquatableArray<UnfollowedUse> Unfollowed)
{
    /// <summary>
    /// The SQL it runs from strings, at any depth, that is read whole: its names are among <see cref="Names"/>, and <see cref="Unfollowed"/> doesn't say that it isn't known. A module that one of them
    /// defines is named and not read, which is for whoever reads definitions.
    /// </summary>
    public EquatableArray<RunText> Texts { get; init; } = [];

    /// <summary>The defaults and rules it binds to a column or a type.</summary>
    public EquatableArray<BoundName> Bound { get; init; } = [];

    /// <summary>The names in <paramref name="fragment"/>.</summary>
    /// <param name="fragment">A body's statements, a query, or any other part of a definition.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="place">Where it is written.</param>
    public static WrittenNames In(TSqlFragment fragment, DatabaseModel model, NamePlace place)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(place);
        return new ModelNames(model).In(fragment, place);
    }

    /// <summary>The names in <paramref name="fragment"/>, by a given list of statements and a resolver that other fragments share.</summary>
    /// <param name="fragment">The fragment.</param>
    /// <param name="resolver">The resolver, which remembers what each name means.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="place">Where it is written.</param>
    /// <param name="rows">The list; a test takes a row out of it.</param>
    internal static WrittenNames In(TSqlFragment fragment, NameResolver resolver, DatabaseModel model, NamePlace place, IReadOnlyDictionary<Type, AccessRow> rows)
    {
        var finder = new WrittenNamesFinder(fragment, resolver, model, place, rows);
        fragment.Accept(finder);
        return finder.Result();
    }
}
