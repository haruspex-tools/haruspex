using System.Reflection;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The tests that decrypt run while no other test of the run does, but for the sweeps that were seen to leave no failed
/// decryption in the server's record (<see cref="RunningAlone"/>).
/// </summary>
public class RunningAloneTests
{
    // In two parts, or this file would be found too.
    private const string Decrypts = "DECRYPT" + "BY";

    private static readonly string[] Folders = ["Haruspex.DifferentialTests", "Shared"];

    /// <summary>
    /// The sweeps' expressions, which run beside the other tests, the functions the query maker calls (<c>QueryMaker/Functions.cs</c>),
    /// the list of what it writes, which sends nothing itself (<c>QueryMaker/Written.cs</c>),
    /// and the calls <c>ArgumentTypeGridTests</c> creates procedures of and never runs. A file added here needs the same check: the tests that run it, by themselves on a server, leave no 0x80090010 among the security errors of its <c>system_health</c> session.
    /// </summary>
    private static readonly string[] BesideTheOthers = ["ArgumentCalls.cs", "AutoPlacement.cs", "CatalogueSweep.cs", "Functions.cs", "Written.cs"];

    [Fact]
    public void The_collection_runs_beside_no_other() =>
        Assert.True(typeof(RunningAlone).GetCustomAttribute<CollectionDefinitionAttribute>()?.DisableParallelization);

    /// <summary>
    /// The source of these tests, and the source they share with the unit tests, is searched for the functions that decrypt,
    /// whichever way a test sends them. Each file that names one must put its tests in the collection, or be one of the sweeps'.
    /// </summary>
    [Fact]
    public void Every_file_whose_tests_decrypt_puts_them_in_it()
    {
        var decrypting = Folders
            .Select(folder => Path.Combine(RepositoryPaths.Root, "tests", folder))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuilt(Path.GetRelativePath(folder, f))))
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => f.Text.Contains(Decrypts, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(BesideTheOthers, decrypting.Select(f => f.File).Where(BesideTheOthers.Contains).Order(StringComparer.Ordinal));
        Assert.Empty(decrypting.Where(f => !BesideTheOthers.Contains(f.File) && !f.Text.Contains("[Collection<RunningAlone>]", StringComparison.Ordinal)).Select(f => f.File));
        Assert.Equal(typeof(RunningAlone), typeof(FunctionObservationTests.Cryptographic).GetCustomAttribute<CollectionAttribute<RunningAlone>>()?.Type);
    }

    private static bool IsBuilt(string file) => file.StartsWith("bin", StringComparison.Ordinal) || file.StartsWith("obj", StringComparison.Ordinal);
}
