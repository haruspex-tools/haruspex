namespace Haruspex.SqlServer.Model;

/// <summary>A schema the source creates.</summary>
/// <param name="Name">Its name.</param>
/// <param name="OnlyIn">
/// The one file whose definitions it is surely there for, where that file's script may stop for good before it
/// (<see cref="SchemaObject.IsGuarded"/>); null where it is there for all.
/// </param>
public sealed record CreatedSchema(string Name, string? OnlyIn = null);
