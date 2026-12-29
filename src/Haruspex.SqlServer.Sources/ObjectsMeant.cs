using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Which of a database's objects a statement may be about, from the name it writes: the one it names, and one whose name the
/// database may take the written one for (<c>dbo.cafe</c> for <c>dbo.[café]</c> under a collation that ignores accents). What takes
/// a claim away asks this, so a name written another way than it is declared never leaves the claim standing.
/// </summary>
/// <remarks>
/// A written name that is itself an object's is that object's alone: were it another's too, the database would hold two objects
/// of one name, and the project wouldn't deploy. Where one may have been dropped before the other was made it would, and then neither's
/// definition is trusted, whatever changes it (<see cref="Replacements"/>).
/// </remarks>
/// <param name="names">How the database compares names.</param>
/// <param name="declared">Every object the source declares.</param>
internal sealed class ObjectsMeant(NameComparison names, IEnumerable<ObjectName> declared)
{
    private readonly HashSet<ObjectName> declared = [.. declared];

    /// <summary>How the database compares names.</summary>
    public NameComparison Names { get; } = names;

    /// <summary>
    /// Whether <paramref name="written"/> may be <paramref name="named"/>. Where it is written without a schema it may be in any,
    /// since SQL Server looks in the caller's default schema first and the source does not say whose.
    /// </summary>
    /// <param name="written">The name as the statement writes it.</param>
    /// <param name="qualified">Whether it is written with its schema.</param>
    /// <param name="named">An object the source declares.</param>
    public bool May(ObjectName written, bool qualified, ObjectName named)
    {
        if (qualified && written.Database is not null)
            return written == named;
        if (WrittenName.HoldsVariable(written) || WrittenName.HoldsVariable(named))
            return MayBe(written.Name, named.Name) && (!qualified || MayBe(written.Schema, named.Schema));
        if (qualified && !NameComparison.Folds(written.Schema, named.Schema) && !Names.May(written.Schema, named.Schema))
            return false;
        var there = new ObjectName(named.Schema, written.Name);
        return there == named || (Names.May(written.Name, named.Name) && !declared.Contains(there));
    }

    /// <summary>
    /// Whether <paramref name="written"/>, with its schema, is surely <paramref name="named"/>: written in another case it may be a second object's, which stood before the script,
    /// unless the collation is known to ignore case. What adds a claim asks this.
    /// </summary>
    /// <param name="written">The name as the statement writes it.</param>
    /// <param name="named">An object the source declares.</param>
    public bool Surely(ObjectName written, ObjectName named) =>
        written == named && Names.Compare(written.Schema, named.Schema) == NameMatch.Same && Names.Compare(written.Name, named.Name) == NameMatch.Same;

    /// <summary>
    /// Whether one part of a name as written, or a column's or a constraint's, may be <paramref name="name"/>: the database may take one for the other, or
    /// some value of a SQLCMD variable in either makes them one (<see cref="WrittenName"/>).
    /// </summary>
    /// <param name="written">The part a statement writes.</param>
    /// <param name="name">The part of the object's own name.</param>
    public bool MayBe(string written, string name) => WrittenName.MayBe(written, name, Names);

    /// <summary>
    /// For a name, those of <paramref name="all"/> that write one it may be, or none that can be read. One that holds a variable may be any, on either side, so it is asked of all.
    /// </summary>
    /// <param name="all">What to look through, such as statements.</param>
    /// <param name="name">The object each is about; null where that isn't known.</param>
    public Func<string, IEnumerable<T>> ByName<T>(IReadOnlyCollection<T> all, Func<T, ObjectName?> name)
    {
        var byName = new NameMap<T>(Names);
        var ofAny = new List<T>();
        foreach (var one in all)
        {
            if (name(one) is { } named && !SqlcmdVariableReference.IsIn(named.Name))
                byName.Add(named.Name, one);
            else
                ofAny.Add(one);
        }

        return named => SqlcmdVariableReference.IsIn(named) ? all : ofAny.Concat(byName.MayBe(named).Select(e => e.Value));
    }

    /// <summary>Whether the source declares an object of this name.</summary>
    public bool Declares(ObjectName name) => declared.Contains(name);

    /// <summary>
    /// For each object, the first of <paramref name="changes"/> that writes another name than its own, but one the database may take for
    /// it; null when none does. A caller leaves out the changes that can only be about the object they name.
    /// </summary>
    /// <param name="changes">Statements, each with the name it writes with its schema.</param>
    public Func<ObjectName, T?> Otherwise<T>(IEnumerable<(ObjectName Written, T Change)> changes)
        where T : class
    {
        var byName = new NameMap<List<(ObjectName Written, T Change)>>(Names);
        foreach (var same in changes.Where(c => c.Written.Database is null).GroupBy(c => c.Written.Name, StringComparer.Ordinal))
            byName.Add(same.Key, [.. same]);
        return named => byName.MayBe(named.Name).SelectMany(e => e.Value)
            .FirstOrDefault(c => c.Written != named && (NameComparison.Folds(c.Written.Schema, named.Schema) || Names.May(c.Written.Schema, named.Schema))).Change;
    }
}
