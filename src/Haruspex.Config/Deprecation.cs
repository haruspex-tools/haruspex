using System.Globalization;

namespace Haruspex.Config;

/// <summary>
/// A name haruspex has renamed but still reads: the old name keeps working exactly as the new one does, and each use warns,
/// naming the new name and the version that removes the old one. Why: docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
/// <param name="Kind">What kind of name it is.</param>
/// <param name="Where">
/// Where the name is, written as the surface snapshot writes it: for a config key, the path of the object that holds it
/// (<c>""</c> for the file's top, <c>procedures.*</c> for any procedure's entry, <c>emit[]</c> for an array's items); for a value,
/// the path of the setting that takes it (<c>objects</c>); for an option, its command (<c>generate</c>); for a command, its parent
/// (<c>""</c> for <c>haruspex</c> itself); for a variable, <c>""</c>.
/// </param>
/// <param name="Old">The name no longer documented: a key, a value, a command, an option as typed (<c>--output</c>, <c>-O</c>) or a variable.</param>
/// <param name="New">The name that replaces it, in the same place, which must exist.</param>
/// <param name="Since">The version of haruspex that first carries the warning, as <c>major.minor.patch</c>.</param>
public sealed record Deprecation(DeprecatedKind Kind, string Where, string Old, string New, string Since)
{
    /// <summary>
    /// The version that removes the old name, computed so that it can't disagree with the rule: from 1.0, the next major version;
    /// before it, the next 0.x minor version, so that even then a release carries the warning before the name goes
    /// (decision 0171, after 0163, which lets a 0.x release change anything).
    /// </summary>
    public string RemovedIn => RemovalOf(Since);

    /// <summary>The version that removes a name first deprecated in <paramref name="since"/>.</summary>
    public static string RemovalOf(string since)
    {
        var version = Parse(since);
        return version.Major == 0 ? $"0.{version.Minor + 1}.0" : $"{version.Major + 1}.0.0";
    }

    /// <summary>A version written <c>major.minor.patch</c>, as a table's entry and <c>HaruspexUpcomingVersion</c> write it.</summary>
    public static Version Parse(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var parts = version.Split('.');
        if (parts.Length != 3 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
            throw new FormatException($"'{version}' is not a version written major.minor.patch.");
        return new Version(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    /// <summary>The old name as a person writes it where it is: <c>outFolder</c>, <c>"loose"</c>, <c>generate --output</c>.</summary>
    public string OldShown => Shown(Old);

    /// <summary>The new name as a person writes it where it is.</summary>
    public string NewShown => Shown(New);

    private string Shown(string name) => Kind switch
    {
        DeprecatedKind.ConfigValue => $"\"{name}\"",
        DeprecatedKind.Option or DeprecatedKind.Command when Where.Length > 0 => $"{Where} {name}",
        _ => name,
    };
}
