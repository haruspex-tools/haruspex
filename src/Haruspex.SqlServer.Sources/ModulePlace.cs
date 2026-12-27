using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>Where a script surely creates a module by a plain <c>CREATE</c>, which raises an error where the module was there before.</summary>
/// <param name="File">The script.</param>
/// <param name="Offset">Where its <c>CREATE</c> begins.</param>
/// <param name="Name">The module, by a name as <see cref="RemovedNames.Written"/> gives one.</param>
/// <param name="Parent">The table or view a trigger is on, which takes the trigger with it; null for a procedure and for a trigger on the database.</param>
/// <param name="DivertedAt">Where the last guard or <c>USE</c> is that may keep the <c>CREATE</c> from running in this database, as <see cref="ScriptProgress.DivertedAt"/> gives it.</param>
internal readonly record struct ModulePlace(string File, int Offset, ObjectName Name, ObjectName? Parent, int DivertedAt);
