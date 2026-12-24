using System.Reflection;
using Haruspex.Cli;

namespace Haruspex.Tests.Documentation;

/// <summary>
/// <c>SECURITY.md</c> says what a run touches. The files it writes are held here to the names the command writes under, so that a new
/// one isn't left out of the page; what it fetches, to the tests of the fetch (<c>OpenApiServiceTests</c>, <c>ConfigReadOnceTests</c>
/// and <c>LoopbackProxyTests</c>).
/// </summary>
public class SecurityPageTests
{
    [Fact]
    public void Every_file_a_run_writes_is_named()
    {
        var names = typeof(HaruspexCli).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name.EndsWith("FileName", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Append(OutputList.FileName)
            .ToList();
        Assert.Contains(HaruspexCli.IrFileName, names);
        Assert.Contains(HaruspexCli.MappingFileName, names);

        var page = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "SECURITY.md"));

        Assert.All(names, n => Assert.Contains($"`{n}`", page, StringComparison.Ordinal));
    }
}
