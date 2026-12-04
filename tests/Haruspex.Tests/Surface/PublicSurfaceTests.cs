using Haruspex.Tests.Snapshotting;

namespace Haruspex.Tests.Surface;

/// <summary>
/// The public surface (<see cref="PublicSurface"/>) is a committed snapshot, so any name renamed or removed shows in a diff a
/// reviewer reads; and no name the last release had leaves it except as the table of deprecations allows: renamed, it stays as a
/// deprecated name, and a deprecated name goes only at its removal version.
/// Why: docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md.
/// </summary>
public class PublicSurfaceTests
{
    /// <summary>The surface of the last release, frozen when <c>HaruspexUpcomingVersion</c> moved past it; none before the first.</summary>
    private static string ReleasedPath => Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.Tests", "Surface", "released-surface.txt");

    [Fact]
    public void The_public_surface_is_as_committed() =>
        Snapshot.Match(PublicSurface.Of(Deprecations.Shipped), "PublicSurfaceTests.Surface", "txt");

    [Fact]
    public void No_name_the_last_release_had_is_gone_except_at_its_removal_version()
    {
        // Before the first release no name has been carried by one, and every name may still change (decision 0163).
        if (!File.Exists(ReleasedPath))
            return;

        Assert.Empty(PublicSurface.Gone(File.ReadAllText(ReleasedPath), PublicSurface.Of(Deprecations.Shipped), PublicSurface.Upcoming));
    }

    [Fact]
    public void A_name_renamed_after_a_release_stays_as_a_deprecated_one()
    {
        var released = PublicSurface.Of(Deprecations.Shipped);
        var renamed = released.Replace("option generate --out\n", "option generate --out-folder\n", StringComparison.Ordinal);

        Assert.Equal(
            ["option generate --out: a released name, gone without a release that warned of it. Put it in the table of deprecations (Deprecations.Shipped) instead."],
            PublicSurface.Gone(released, renamed, "0.2.0"));
        Assert.Empty(PublicSurface.Gone(released, renamed + "deprecated option generate --out -> generate --out-folder (since 0.2.0, removed in 0.3.0)\n", "0.2.0"));
    }

    [Fact]
    public void A_deprecated_name_goes_only_at_its_removal_version()
    {
        const string Deprecated = "deprecated option generate --output -> generate --out (since 0.1.0, removed in 0.2.0)\n";
        var current = PublicSurface.Of(Deprecations.Shipped);

        Assert.Equal(
            ["deprecated option generate --output -> generate --out: removed before its removal version, 0.2.0; this is 0.1.1."],
            PublicSurface.Gone(current + Deprecated, current, "0.1.1"));
        Assert.Empty(PublicSurface.Gone(current + Deprecated, current, "0.2.0"));
    }

    [Fact]
    public void An_exit_code_or_a_variable_haruspex_reads_can_not_leave_the_surface()
    {
        var current = PublicSurface.Of(Deprecations.Shipped);
        var lines = current.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.All(lines.Where(l => l.StartsWith("exit code ", StringComparison.Ordinal) || l.StartsWith("variable ", StringComparison.Ordinal)), line =>
            Assert.Single(PublicSurface.Gone(current, current.Replace(line + "\n", "", StringComparison.Ordinal), "9.0.0")));
    }
}
