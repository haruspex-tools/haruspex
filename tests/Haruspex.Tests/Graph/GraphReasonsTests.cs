using System.Reflection;
using Haruspex.SqlServer.Graph;

namespace Haruspex.Tests.Graph;

/// <summary>The reasons are open, so a reader learns a new one from the README alone: each constant is in its table, and nothing else is.</summary>
public class GraphReasonsTests
{
    [Fact]
    public void Each_reason_is_in_the_readme_and_no_other_is()
    {
        var reasons = typeof(UnresolvedReasons).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).Order(StringComparer.Ordinal);
        var documented = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "src", "Haruspex.SqlServer.Graph", "README.md"))
            .SkipWhile(l => l != "## What can't be told").Skip(1).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal)).Where(l => l.StartsWith("| `", StringComparison.Ordinal)).Select(l => l.Split('`')[1]);

        Assert.Equal(reasons, documented.Order(StringComparer.Ordinal));
    }
}
