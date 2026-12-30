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

    /// <summary>What an object's full name means.</summary>
    /// <param name="name">The name, of this database.</param>
    public NameMeaning Named(ObjectName name) => resolver.Object(new NameParts(null, null, name.Schema, name.Name), SchemaSearch.Caller);

    /// <summary>What an assembly's name means.</summary>
    /// <param name="name">The name.</param>
    public NameMeaning Assembly(string name) => resolver.Assembly(name);
}
