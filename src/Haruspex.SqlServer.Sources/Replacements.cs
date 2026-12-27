using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The declared objects that may have been taken away and made again under another spelling of their names: <c>dbo.cafe</c>, where a
/// script drops <c>dbo.[café]</c> and creates it, under a collation that ignores accents. The source then declares two objects where
/// the database has one, and neither definition is known to be the one it has.
/// </summary>
/// <remarks>
/// <para>
/// Without a statement that may take the name away, two declared names are two objects: the second <c>CREATE</c> of one would be refused.
/// </para>
/// <para>
/// Where every statement writes the name as declared, this says nothing. The scripts' order (<see cref="ScriptDefinitions{T}"/>) and the
/// error for a second definition (HAR1002) settle that. The order isn't followed here, so a drop counts wherever it stands. SQL built at
/// run time isn't read, as elsewhere (<see cref="WeakeningStatements"/>).
/// </para>
/// </remarks>
internal sealed class Replacements
{
    private readonly NameMap<NameChange> made;
    private readonly NameMap<NameChange> taken;
    private readonly IReadOnlyList<SourceLocation> notRead;
    private readonly Dictionary<ObjectName, Redefinition> objects = [];
    private readonly List<NameChange> changes = [];

    /// <summary>Reads every name made and taken away.</summary>
    /// <param name="names">How the database compares names.</param>
    /// <param name="written">Every name a statement makes or takes away (<see cref="SchemaDeclarations.NamesWritten"/>).</param>
    /// <param name="notRead">Every statement that may take any name away (<see cref="SchemaDeclarations.NamesNotRead"/>).</param>
    public Replacements(NameComparison names, IReadOnlyList<NameChange> written, IReadOnlyList<SourceLocation> notRead)
    {
        Names = names;
        this.notRead = notRead;
        made = new(names);
        taken = new(names);
        foreach (var change in written)
        {
            if (change.Name is { } name)
                (change.Appears ? made : taken).Add(name, change);
        }
    }

    private NameComparison Names { get; }

    /// <summary>
    /// For each object found replaced, a statement that takes its name away and one that makes it: what leaves the name's meaning unknown
    /// wherever it is read (<see cref="DatabaseModel.Replaced"/>).
    /// </summary>
    public IReadOnlyList<NameChange> Changes => changes;

    /// <summary>The change to record on an object found replaced; null for any other.</summary>
    public Redefinition? Object(ObjectName name) => objects.GetValueOrDefault(name);

    /// <summary>Finds whether a declared object may have been replaced.</summary>
    /// <param name="space">The set of names it is in.</param>
    /// <param name="name">Its name.</param>
    /// <param name="at">Where its definition is.</param>
    public void Ask(NameSet space, ObjectName name, SourceLocation at)
    {
        bool MayBeIts(NameChange change) =>
            change.Space == space && (change.Schema is null || NameComparison.Folds(change.Schema, name.Schema) || Names.May(change.Schema, name.Schema));
        bool IsSpeltOtherwise(NameChange change) =>
            (change.Name is { } written && !NameComparison.Folds(written, name.Name)) || (change.Schema is { } schema && !NameComparison.Folds(schema, name.Schema));

        var drops = taken.MayBe(name.Name).Select(e => e.Value).Where(MayBeIts).ToList();
        if (drops.Count == 0 && notRead.Count == 0)
            return;
        var isDroppedOtherwise = drops.Any(IsSpeltOtherwise);
        if (made.MayBe(name.Name).Select(e => e.Value).FirstOrDefault(c => MayBeIts(c) && c.At != at && (isDroppedOtherwise || IsSpeltOtherwise(c))) is not { } maker)
            return;

        var drop = drops.Count > 0 ? drops[0] : new NameChange(space, name.Schema, name.Name, Appears: false, "sp_rename", notRead[0]);
        changes.Add(drop with { Schema = name.Schema, Name = name.Name });
        changes.Add(maker);
        if (space == NameSet.Objects)
            objects.TryAdd(name, new Redefinition(name, RedefiningStatement.OtherSpelling, maker.At) { Timing = maker.Timing });
    }
}
