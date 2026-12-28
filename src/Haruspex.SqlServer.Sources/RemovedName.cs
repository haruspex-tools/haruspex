using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>An object that something may take away, or part of which it may (<see cref="RemovedNames"/>).</summary>
/// <param name="Name">Its name, a part of which may be any where it holds a variable; <see cref="WrittenName.Any"/> where it isn't known.</param>
/// <param name="MayBeTable">Whether it may be a table, as what a <c>DROP TRIGGER</c> names can't.</param>
/// <param name="IsBegun">Whether a string only begins its removal, so that the name is in no text: <see cref="WrittenName.Any"/> then stands for it.</param>
internal readonly record struct RemovedName(ObjectName Name, bool MayBeTable, bool IsBegun = false);
