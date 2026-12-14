namespace Haruspex.Tests.Packaging;

/// <summary>
/// The IR package's conformance kit (<c>packaging/npm/ir/conformance.mjs</c>), which holds a backend to the rows SQL Server returned
/// for the fixtures, is right about backends known to be right: haruspex's own, as their snapshots are. It must accept each, with
/// every value it can't refuse named, and report each fault planted in them (<c>tests/emit-check/src/conformance.mjs</c>).
/// </summary>
public class ConformanceKitTests
{
    [Theory]
    [InlineData("zod")]
    [InlineData("valibot")]
    [InlineData("jsonschema")]
    public void The_kit_passes_haruspex_s_own_backend_and_reports_each_fault_planted_in_it(string library)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, $"the conformance kit was not run over the {library} snapshots");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Inside the npm package, so that the modules written there find the library.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "conformance.mjs"), folder, library], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The conformance kit failed over {library} ({why}):\n{output}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
