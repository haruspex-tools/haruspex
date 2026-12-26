using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// An object a script renames or moves before it creates another of the name: <c>EXEC sp_rename 'dbo.plant', 'plant_old'</c>, then
/// <c>CREATE TABLE dbo.plant</c>. The script runs in its order, so the name is the new object's, unless another statement takes the name away
/// or gives it to another object: the <c>CREATE</c> may then fail, or its object be the one set aside.
/// </summary>
/// <param name="Taken">The name taken away.</param>
/// <param name="Definitions">Where the script then defines it.</param>
internal sealed record SetAside(NameChange Taken, EquatableArray<SourceLocation> Definitions)
{
    /// <summary>Whether another statement of <paramref name="written"/> may take the name away or give it to another object.</summary>
    /// <param name="written">Every name a statement makes or takes away (<see cref="SchemaDeclarations.NamesWritten"/>).</param>
    /// <param name="names">How the database compares names.</param>
    public bool IsDoubted(IEnumerable<NameChange> written, NameComparison names) =>
        Taken is not { Schema: { } schema, Name: { } name }
        || written.Any(c => c.Space == Taken.Space && c != Taken && c.MayName(schema, name, names) && !(c is { Appears: true, Move: null } && Definitions.Contains(c.At)));
}
