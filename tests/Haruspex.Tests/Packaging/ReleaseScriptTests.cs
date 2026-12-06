namespace Haruspex.Tests.Packaging;

/// <summary>
/// The scripts the release workflow runs beside the npm ones, in <c>packaging/release</c>: the guard that refuses a tag before
/// anything is built. Their tests are JavaScript, run by Node's own test runner, as <see cref="NpmPackagingTests"/> runs the npm
/// packages' tests.
/// </summary>
public class ReleaseScriptTests
{
    [Fact]
    public void The_release_scripts_pass_their_node_tests()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.Root, "the release scripts' tests were not run");

        Assert.True(
            EmitCheckPackage.TryRun("node", ["--test", "packaging/release/test/*.test.mjs"], RepositoryPaths.Root, out var output, out var why),
            $"node --test failed ({why}):\n{output}");
    }
}
