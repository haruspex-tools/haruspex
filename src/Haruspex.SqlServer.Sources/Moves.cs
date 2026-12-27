using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// Which of the declared tables and modules may have another object in their place, by the statements that rename or move one: the
/// definition the model holds is then no longer known to be the one its name has.
/// </summary>
/// <remarks>
/// A read of a name asks the model itself (<see cref="DatabaseModel.Replaced"/>). What a table's or a module's own definition is trusted for
/// without a read of its name, as a procedure's results or the columns an <c>OUTPUT</c> gives, asks its <see cref="Redefinition"/>.
/// </remarks>
internal sealed class Moves
{
    private readonly NameMap<NameChange> changes;
    private readonly List<NameChange> ofAny = [];

    /// <summary>Reads every change of an object's name.</summary>
    /// <param name="changes">Every statement that may make a name appear or take one away, in the order read.</param>
    /// <param name="names">How the database compares names.</param>
    public Moves(IEnumerable<NameChange> changes, NameComparison names)
    {
        Names = names;
        this.changes = new(names);
        foreach (var change in changes.Where(c => c.Space == NameSet.Objects))
        {
            if (change.Name is { } named)
                this.changes.Add(named, change);
            else
                ofAny.Add(change);
        }
    }

    private NameComparison Names { get; }

    /// <summary>The rename or the transfer that may put another object in the place of <paramref name="name"/>; null when none may.</summary>
    /// <param name="name">A declared object's name.</param>
    public Redefinition? Of(ObjectName name)
    {
        var named = Named(name);
        var replacing = NameChange.Replacing(named);
        return replacing is not null && (replacing.Move is null ? named.Find(c => c.Move is not null) : replacing) is { Move: { } statement } move
            ? new Redefinition(name, statement, move.At) { Timing = move.Timing, IsOfAny = move.IsOfAny, IsThroughVariable = move.IsThroughVariable }
            : null;
    }

    /// <summary>
    /// As <see cref="Of(ObjectName)"/>, for a procedure that a statement drops and another gives its name to a new object: a call of it by its
    /// name runs what is there.
    /// </summary>
    /// <param name="procedure">The procedure.</param>
    public Redefinition? Of(Procedure procedure)
    {
        var named = Named(procedure.Name);
        return NameChange.Replacing(named) is not null && named.Find(c => !c.Appears && MayTakeProcedure(c)) is { } drop
            ? new Redefinition(procedure.Name, drop.Move ?? RedefiningStatement.DropProcedure, drop.At) { Timing = drop.Timing, IsOfAny = drop.IsOfAny, IsThroughVariable = drop.IsThroughVariable }
            : null;
    }

    /// <summary>Whether what a statement takes away may be a procedure: a <c>DROP</c> of another kind of object leaves one where it is.</summary>
    private static bool MayTakeProcedure(NameChange change) =>
        !change.Statement.StartsWith("DROP ", StringComparison.Ordinal) || change.Statement.StartsWith("DROP PROC", StringComparison.Ordinal);

    private List<NameChange> Named(ObjectName name) => [.. changes.MayBe(name.Name).Select(e => e.Value).Concat(ofAny).Where(c => c.MayName(name.Schema, name.Name, Names))];
}
