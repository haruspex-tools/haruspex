using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where SQL Server takes the extended property <c>haruspex.results</c>, which declares a procedure's results in the SQL: the
/// observation decision 0152's reading rests on. Observed on SQL Server 2025 RTM-CU10, a SAFE assembly compiled from source
/// (<see cref="ClrDatabase"/>).
/// </summary>
public class ClrResultsObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task The_server_takes_the_property_on_a_clr_procedure_a_numbered_group_and_a_function_and_refuses_it_on_one_number_twice_and_past_7500_bytes()
    {
        await using var clr = await ClrDatabase.CreateAsync(server);
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.apply_changes @group nvarchar(64) AS EXTERNAL NAME Shelf.[Shelf].Apply;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.get_member AS SELECT 1 AS member_id;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.get_member;2 AS SELECT 2 AS member_id;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.member_count() RETURNS int AS BEGIN RETURN 1; END;");

        // A CLR procedure takes it as any procedure does, and so does a function, which haruspex refuses (HAR4115).
        await clr.ExecuteAsync("EXEC sp_addextendedproperty N'haruspex.results', N'schemas/apply-changes.results.json', N'SCHEMA', N'dbo', N'PROCEDURE', N'apply_changes';");
        await clr.ExecuteAsync("EXEC sp_addextendedproperty N'haruspex.results', N'schemas/count.results.json', N'SCHEMA', N'dbo', N'FUNCTION', N'member_count';");

        // One number of a numbered procedure takes none, though its group's name does; and a second of a name that differs only in
        // case is the same property.
        await clr.ExecuteAsync("EXEC sp_addextendedproperty N'haruspex.results', N'schemas/member.results.json', N'SCHEMA', N'dbo', N'PROCEDURE', N'get_member';");
        Assert.Equal(" ! 15135", (await clr.CallAsync("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dbo', N'PROCEDURE', N'get_member;2';")).ToString());
        Assert.Equal(" ! 15233", (await clr.CallAsync("EXEC sp_addextendedproperty N'HARUSPEX.RESULTS', N'b.json', N'SCHEMA', N'dbo', N'PROCEDURE', N'apply_changes';")).ToString());
        // A value holds 7,500 bytes at most, which is why the property names a file rather than holding the declaration.
        Assert.Equal(" ! 15097", (await clr.CallAsync("DECLARE @v nvarchar(4000) = REPLICATE(N'x', 3751); EXEC sp_addextendedproperty N'haruspex.size', @v, N'SCHEMA', N'dbo', N'PROCEDURE', N'get_member';")).ToString());

        Assert.Equal(
            "o,v: apply_changes,schemas/apply-changes.results.json;get_member,schemas/member.results.json;member_count,schemas/count.results.json",
            (await clr.CallAsync("""
                SELECT OBJECT_NAME(p.major_id) AS o, CAST(p.value AS nvarchar(100)) AS v
                FROM sys.extended_properties AS p WHERE p.name = N'haruspex.results' ORDER BY o;
                """)).ToString());
    }
}
