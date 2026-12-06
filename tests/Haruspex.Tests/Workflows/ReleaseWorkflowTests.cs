namespace Haruspex.Tests.Workflows;

/// <summary>
/// The release workflow, <c>.github/workflows/release.yml</c>, refuses a tag before it builds anything, publishes only from a
/// pushed tag, and lets only the three jobs that publish write: the attestations, the GitHub Release and npm. The guard's own
/// rules are tested in <c>packaging/release/test</c> (<see cref="Packaging.ReleaseScriptTests"/>); this holds the workflow to
/// running it, since neither actionlint nor zizmor knows that a job must wait for it. Why it is built this way:
/// <c>docs/decisions/0177-a-release-is-built-and-published-by-one-workflow-from-a-tag.md</c>.
/// </summary>
public class ReleaseWorkflowTests
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(RepositoryPaths.Root, ".github", "workflows", name));

    private static readonly string[] Publishing = ["attest", "release", "npm"];

    [Fact]
    public void Only_the_jobs_that_publish_may_write_and_each_only_what_it_needs()
    {
        var text = Read("release.yml");

        Assert.Equal(
            ["attest: attestations: write", "attest: id-token: write", "npm: id-token: write", "release: contents: write"],
            WorkflowText.Permissions(text).Where(p => p.Level != "read").Select(p => $"{p.Job}: {p.Name}: {p.Level}").Order(StringComparer.Ordinal));
        Assert.Contains("\npermissions: {}\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_guard_job_runs_the_guard_and_every_other_job_waits_for_it()
    {
        var jobs = WorkflowText.Jobs(Read("release.yml"));

        Assert.Contains("node packaging/release/guard.mjs --ref \"$GITHUB_REF\" --commit \"$GITHUB_SHA\"", jobs["guard"], StringComparison.Ordinal);
        Assert.Empty(WorkflowText.Needs(jobs["guard"]));
        Assert.All(jobs.Where(j => j.Key != "guard"), j => Assert.Contains("guard", WorkflowText.Needs(j.Value)));
    }

    [Fact]
    public void Only_a_pushed_tag_publishes_and_the_dry_run_follows_the_event_not_an_input()
    {
        var text = Read("release.yml");
        var jobs = WorkflowText.Jobs(text);

        Assert.Contains("if [ \"$GITHUB_EVENT_NAME\" != push ]; then dry=(--dry-run); fi", jobs["guard"], StringComparison.Ordinal);
        Assert.DoesNotContain("inputs:", text, StringComparison.Ordinal);
        Assert.All(Publishing, job => Assert.Equal("needs.guard.outputs.publish == 'true'", WorkflowText.Condition(jobs[job])));
        Assert.All(jobs.Keys.Except(Publishing), job => Assert.Equal("", WorkflowText.Condition(jobs[job])));
    }

    [Fact]
    public void Npm_is_published_after_the_release_from_its_environment()
    {
        var jobs = WorkflowText.Jobs(Read("release.yml"));

        Assert.Contains("release", WorkflowText.Needs(jobs["npm"]));
        Assert.Contains("attest", WorkflowText.Needs(jobs["release"]));
        Assert.Contains("assemble", WorkflowText.Needs(jobs["attest"]));
        Assert.Contains("\n    environment: release\n", jobs["npm"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_release_and_ci_build_with_the_same_jobs()
    {
        var release = WorkflowText.Jobs(Read("release.yml"));
        var ci = WorkflowText.Jobs(Read("ci.yml"));

        Assert.Contains("uses: ./.github/workflows/build.yml", release["build"], StringComparison.Ordinal);
        Assert.Contains("release: ${{ needs.guard.outputs.version }}", release["build"], StringComparison.Ordinal);
        Assert.Contains("uses: ./.github/workflows/build.yml", ci["build"], StringComparison.Ordinal);
        Assert.DoesNotContain("release:", ci["build"], StringComparison.Ordinal);
        Assert.DoesNotContain(ci.Keys, k => k is "native" or "npm-pack" or "npm-install");
        Assert.Equal(
            ["contents: read"],
            WorkflowText.Permissions(Read("build.yml")).Select(p => $"{p.Name}: {p.Level}"));
    }

    [Fact]
    public void A_job_s_needs_and_condition_are_read_from_its_own_lines_not_a_step_s_or_another_job_s()
    {
        var jobs = WorkflowText.Jobs("jobs:\n  x:\n    needs: [guard, build]\n    if: a == b # why\n    steps:\n      - if: c\n  y:\n    steps:\n      - if: d\n");

        Assert.Equal(["guard", "build"], WorkflowText.Needs(jobs["x"]));
        Assert.Equal("a == b", WorkflowText.Condition(jobs["x"]));
        Assert.Empty(WorkflowText.Needs(jobs["y"]));
        Assert.Equal("", WorkflowText.Condition(jobs["y"]));
    }
}
