using Haruspex.Cli;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>That reading a long list of set operations takes work that grows with its length and not with the square of it, counted by the memory asked for, which a busy machine doesn't change.</summary>
public class SetOperationGrowthTests
{
    [Theory]
    [InlineData("UNION")]
    [InlineData("UNION ALL")]
    [InlineData("EXCEPT")]
    [InlineData("INTERSECT")]
    public void A_list_of_queries_twice_as_long_asks_for_about_twice_the_memory(string operation)
    {
        Asked(operation, 50);
        var (one, two, four) = (Asked(operation, 200), Asked(operation, 400), Asked(operation, 800));

        // Work that grows with the length adds twice as much for the second step as for the first, and with the square of it four times.
        Assert.InRange((double)(four - two) / (two - one), 1, 2.8);
    }

    private static long Asked(string operation, int queries)
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", "CREATE TABLE dbo.plant (id int NOT NULL, height int NULL);\nGO\nCREATE PROCEDURE dbo.p AS "
            + string.Join($"\n{operation} ", Enumerable.Range(0, queries).Select(i => $"SELECT height, N'a' AS t FROM dbo.plant WHERE id <> {i}")) + ";");
        var project = SqlProject.Load(dir.Path);
        var before = GC.GetAllocatedBytesForCurrentThread();
        project.Infer([new ObjectName("dbo", "p")], HaruspexConfig.None(".")).Expected();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
