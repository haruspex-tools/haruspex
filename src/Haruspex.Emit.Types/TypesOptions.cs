using Haruspex.Ir;

namespace Haruspex.Emit.Types;

/// <summary>
/// Settings for the types emitter. The emitter never reads the config file: whoever composes the tool (the CLI) maps the
/// config's settings to these.
/// </summary>
/// <remarks>
/// There is no setting for a key a type doesn't list: a type says nothing of one, and Zod infers the same type from an object
/// that strips unknown keys and one that refuses them.
/// </remarks>
public sealed record TypesOptions
{
    /// <summary>
    /// For a module split into files, the specifier a module imports the shared file by: <c>./shared.types.js</c>, the file the CLI
    /// writes beside the modules. Unused by a module of one file.
    /// </summary>
    public string SharedModule { get; init; } = "./shared.types.js";

    /// <summary>
    /// Which fields a comment explains (<c>"comments"</c> in the config file): the surprises by default, every field, or none
    /// (<c>docs/decisions/0079-a-surprise-is-explained-where-it-is-written.md</c>). The notes that say what a type can't are
    /// written whatever this says.
    /// </summary>
    public IrComments Comments { get; init; } = IrComments.Surprises;
}
