namespace Haruspex.SqlServer.Semantics;

/// <summary>A name's parts, as a statement or a string writes them.</summary>
/// <param name="Server">The linked server; null where none is written.</param>
/// <param name="Database">The database; null where none is written.</param>
/// <param name="Schema">The schema; null where none is written, as in <c>hive</c> and <c>apiary..hive</c>.</param>
/// <param name="Name">The last part.</param>
internal sealed record NameParts(string? Server, string? Database, string? Schema, string Name)
{
    /// <summary>The parts joined by dots, without brackets.</summary>
    public override string ToString() => string.Join('.', new[] { Server, Database, Schema, Name }.SkipWhile(p => p is null).Select(p => p ?? ""));
}
