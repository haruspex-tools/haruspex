namespace Haruspex.Tests.Inference;

// A MERGE into a recursive CTE refuses its module (docs/decisions/0296).
public partial class RefusedObjectTests
{
    private const string Itself = "WITH q AS (SELECT id, v, w FROM dbo.k UNION ALL SELECT q.id, q.v, q.w + 1 FROM q WHERE q.w < 3)";

    [Theory]
    [InlineData($"{Itself} MERGE q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN DELETE;")]
    [InlineData($"{Itself} MERGE Q AS t USING dbo.o AS o ON o.id = {Date} WHEN MATCHED THEN UPDATE SET o.v = 1;")]
    [InlineData($"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 WHEN NOT MATCHED THEN INSERT (v, v) VALUES (1, 1);")]
    [InlineData($"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 WHEN MATCHED THEN DELETE; SELECT dbo.gone(1) AS z")]
    public void A_merge_into_a_recursive_cte_refuses_the_module(string write) =>
        Assert.Contains("the MERGE writes to the recursive CTE q, which SQL Server refuses (error 4417, unless it finds another error first), so the procedure cannot be created; write to the table itself", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write))).Message, StringComparison.Ordinal);

    [Fact]
    public void A_fault_of_what_the_merge_reads_comes_before_its_recursive_target() =>
        Assert.Contains("(error 206)", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, $"{Itself} MERGE q USING (SELECT 1 + {Date} AS id) AS o ON o.id = 1 WHEN MATCHED THEN DELETE;"))).Message, StringComparison.Ordinal);

    [Theory]
    // Through another CTE the server creates it.
    [InlineData($"{Itself}, z AS (SELECT * FROM q) MERGE z USING dbo.o AS o ON o.id = z.id WHEN MATCHED THEN UPDATE SET v = 1;")]
    [InlineData($"{Itself} MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET v = 1;")]
    // A CTE that reads the table of its own name, and one whose name the collation only may take for the one it reads.
    [InlineData("WITH k AS (SELECT id, v, w FROM dbo.k) MERGE k USING dbo.o AS o ON o.id = k.id WHEN MATCHED THEN UPDATE SET v = 1;")]
    [InlineData("WITH q AS (SELECT id, v, w FROM dbo.k UNION ALL SELECT id, v, w FROM [\uFF51]) MERGE q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET v = 1;")]
    // Over what isn't there.
    [InlineData($"{Itself} MERGE q USING dbo.gone AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET v = 1;")]
    public void A_merge_the_server_takes_or_may_take_with_a_recursive_cte_refuses_nothing(string write) =>
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write)));
}
