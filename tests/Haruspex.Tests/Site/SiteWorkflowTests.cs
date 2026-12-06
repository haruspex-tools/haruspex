using Haruspex.Tests.Workflows;

namespace Haruspex.Tests.Site;

/// <summary>
/// The Pages workflow, <c>.github/workflows/site.yml</c>, grants nothing by default and lets only its deploy job write: Pages and
/// the OIDC token, there alone. Neither actionlint nor zizmor's default persona notices a write permission added to the build job,
/// which checks out the repository and runs its code, so this reads the file for it.
/// </summary>
public class SiteWorkflowTests
{
    private static string Workflow => Path.Combine(RepositoryPaths.Root, ".github", "workflows", "site.yml");

    [Fact]
    public void Only_the_deploy_job_may_write_and_only_to_pages_and_the_oidc_token()
    {
        var text = File.ReadAllText(Workflow);

        Assert.Equal(
            ["deploy: id-token: write", "deploy: pages: write"],
            Permissions(text).Where(p => p.Level != "read").Select(p => $"{p.Job}: {p.Name}: {p.Level}").Order(StringComparer.Ordinal));
        Assert.Contains("\npermissions: {}\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_write_permission_in_the_build_job_is_found() =>
        Assert.Contains(
            ("build", "pages", "write"),
            Permissions("jobs:\n  build:\n    permissions:\n      contents: read\n      pages: write # planted\n  deploy:\n    permissions:\n      id-token: write\n"));

    [Theory]
    [InlineData("    permissions: write-all")]
    [InlineData("    permissions: { contents: read, pages: write }")]
    [InlineData("    permissions: read-all")]
    public void A_permissions_line_in_any_form_but_a_block_or_none_is_refused_rather_than_read(string line) =>
        Assert.Contains(
            ("build", "permissions", "not read: write each permission on a line of its own, under permissions:"),
            Permissions($"jobs:\n  build:\n{line}\n    steps: []\n"));

    [Fact]
    public void A_write_permission_at_the_top_is_found() =>
        Assert.Contains(("", "pages", "write"), Permissions("permissions:\n  pages: write\njobs:\n  build:\n    steps: []\n"));

    private static List<(string Job, string Name, string Level)> Permissions(string workflow) => WorkflowText.Permissions(workflow);
}
