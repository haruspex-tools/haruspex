namespace Haruspex.Config;

/// <summary>
/// What kind of name a deprecation renames, which decides where the old name is still read and which code warns of it: HAR3026
/// for the config file's, HAR6047 for the command line's and the environment's.
/// </summary>
/// <remarks>
/// An argument's name is never typed, so it can't be renamed, and isn't a kind here. Exit codes and diagnostic codes are never
/// deprecated: an exit code's meaning never changes, and a diagnostic code is retired, never renamed (decision 0036).
/// </remarks>
public enum DeprecatedKind
{
    /// <summary>A key of the config file, in one object: <c>procedures.*.outName</c> renamed <c>name</c>.</summary>
    ConfigKey,

    /// <summary>A word a setting of the config file takes: <c>"loose"</c> as <c>objects</c>' value, renamed <c>"strip"</c>.</summary>
    ConfigValue,

    /// <summary>A command: <c>build</c> renamed <c>generate</c>.</summary>
    Command,

    /// <summary>An option of a command, or one of its short aliases: <c>generate --output</c> renamed <c>--out</c>.</summary>
    Option,

    /// <summary>An environment variable haruspex reads: <c>HARUSPEX_OLD_X</c> renamed <c>HARUSPEX_X</c>.</summary>
    EnvironmentVariable,
}
