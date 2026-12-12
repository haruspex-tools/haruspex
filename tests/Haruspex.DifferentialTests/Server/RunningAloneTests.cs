using System.Reflection;

namespace Haruspex.DifferentialTests.Server;

/// <summary>Every test that decrypts runs while no other test of the run does (<see cref="RunningAlone"/>).</summary>
public class RunningAloneTests
{
    // In two parts, or this file would be found too.
    private const string Decrypts = "DECRYPT" + "BY";

    [Fact]
    public void The_collection_runs_beside_no_other() =>
        Assert.True(typeof(RunningAlone).GetCustomAttribute<CollectionDefinitionAttribute>()?.DisableParallelization);

    /// <summary>
    /// The source is searched for the functions that decrypt, whichever way a test sends them, and each file that names one must
    /// put its tests in the collection.
    /// </summary>
    [Fact]
    public void Every_file_whose_tests_decrypt_puts_them_in_it()
    {
        var project = Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests");
        var decrypting = Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(project, f).StartsWith("bin", StringComparison.Ordinal) && !Path.GetRelativePath(project, f).StartsWith("obj", StringComparison.Ordinal))
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => f.Text.Contains(Decrypts, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(decrypting);
        Assert.Empty(decrypting.Where(f => !f.Text.Contains("[Collection<RunningAlone>]", StringComparison.Ordinal)).Select(f => f.File));
        Assert.Equal(typeof(RunningAlone), typeof(FunctionObservationTests.Cryptographic).GetCustomAttribute<CollectionAttribute<RunningAlone>>()?.Type);
    }
}
