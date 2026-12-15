using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A statement may make an object of the name appear, or take one away, in a schema the search looks in before the one it finds, or
/// in that one (<see cref="NameChange"/>): which object the name means depends on whether that statement has run, which nothing says.
/// </summary>
/// <param name="Changes">Every such statement, the first read first.</param>
/// <param name="Found">What the name means while none has run, as <see cref="OneObject"/> or <see cref="SeveralObjects"/> would give; empty for none.</param>
public sealed record ChangedName(EquatableArray<NameChange> Changes, EquatableArray<SchemaObject> Found) : SchemaNameResolution;
