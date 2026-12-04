using Haruspex.Collections;

namespace Haruspex.Config;

/// <summary>
/// The table of deprecations: every name haruspex has renamed and still reads, with its replacement and when it goes. One table,
/// for the config file, the command line and the environment alike, from which the warnings come, and against which the config
/// file's schema (its <c>deprecated</c> marks), <c>--help</c> and the pages of HAR3026 and HAR6047 are checked
/// (<c>DeprecationTableTests</c>). Why: docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
/// <remarks>
/// <para>
/// The reader and the command line take a table, by default <see cref="Shipped"/>, so a test can plant one of invented names
/// and prove the mechanism on names that never ship: the tests' own table is kept apart, and a test fails if the two share a
/// name.
/// </para>
/// <para>
/// Never rename or remove a key, a value, a command, an option or a variable without an entry here (CONTRIBUTING.md). An entry
/// stays until the version that removes its name; then the old name, and the entry, go in the same change.
/// </para>
/// </remarks>
/// <param name="Entries">Every entry, in the order written.</param>
public sealed record Deprecations(EquatableArray<Deprecation> Entries)
{
    /// <summary>The table this build of haruspex ships: empty, since no name has been renamed since a release carried it.</summary>
    public static Deprecations Shipped { get; } = new([]);

    /// <summary>The entries of one kind.</summary>
    public IEnumerable<Deprecation> Of(DeprecatedKind kind) => Entries.Where(e => e.Kind == kind);
}
