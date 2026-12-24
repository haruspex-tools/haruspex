namespace Haruspex.Tests.Workflows;

/// <summary>
/// The release workflow, <c>.github/workflows/release.yml</c>, refuses a tag before it builds anything, publishes only from a
/// pushed tag, lets only the three jobs that publish write (npm, the attestations and the GitHub Release), and publishes to
/// npm first, in the environment whose approval comes before anything else is published. The guard's own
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
    public void The_guard_may_read_ci_s_runs_and_only_its_own_step_has_the_token()
    {
        var text = Read("release.yml");
        var guard = WorkflowText.Jobs(text)["guard"];

        Assert.Equal(["actions: read", "contents: read"], WorkflowText.Permissions(text).Where(p => p.Job == "guard").Select(p => $"{p.Name}: {p.Level}").Order(StringComparer.Ordinal));
        var steps = guard.Split("\n      - ");
        Assert.Contains("GH_TOKEN: ${{ github.token }}", Assert.Single(steps, s => s.Contains("guard.mjs", StringComparison.Ordinal) && s.StartsWith("id: guard\n", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Single(steps, s => s.Contains("GH_TOKEN", StringComparison.Ordinal));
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
    public void Npm_publishes_first_and_alone_in_the_environment_so_one_approval_comes_before_anything_is_published()
    {
        var jobs = WorkflowText.Jobs(Read("release.yml"));

        Assert.Contains("assemble", WorkflowText.Needs(jobs["npm"]));
        Assert.Contains("npm", WorkflowText.Needs(jobs["attest"]));
        Assert.Contains("attest", WorkflowText.Needs(jobs["release"]));
        Assert.Equal(["npm"], jobs.Where(j => j.Value.Contains("\n    environment:", StringComparison.Ordinal)).Select(j => j.Key));
        Assert.Contains("\n    environment: release\n", jobs["npm"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_dry_run_s_artifacts_are_kept_a_day_and_a_release_s_a_week()
    {
        var jobs = WorkflowText.Jobs(Read("release.yml"));

        Assert.Contains("artifact-days: ${{ needs.guard.outputs.publish == 'true' && 7 || 1 }}", jobs["build"], StringComparison.Ordinal);
        Assert.Contains("retention-days: ${{ needs.guard.outputs.publish == 'true' && 7 || 1 }}", jobs["assemble"], StringComparison.Ordinal);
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
