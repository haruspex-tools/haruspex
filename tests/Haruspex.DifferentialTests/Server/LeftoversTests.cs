using System.Globalization;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// What a killed run left is swept by the first run to start a day later: its databases, with the trust of each one's assembly,
/// and the trust of an assembly whose database is gone. The sweep is run here for names only this test uses, with no day to wait.
/// </summary>
public sealed class LeftoversTests(SqlServerFixture server)
{
    [Fact]
    public async Task What_a_killed_run_left_is_swept_once_it_is_old_enough_and_not_before()
    {
        var token = TestContext.Current.CancellationToken;
        var prefix = $"haruspex_test_left_{Guid.NewGuid():N}_";
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(token);

        // A trust needs no assembly to be given, only its hash. Two are of databases: one still there, and one gone.
        await server.CreateAsync(prefix + "standing", collation: null);
        await using (var leave = session.Command($"""
            DECLARE @standing varbinary(64) = HASHBYTES('SHA2_512', N'{prefix}standing'), @gone varbinary(64) = HASHBYTES('SHA2_512', N'{prefix}gone');
            EXEC sys.sp_add_trusted_assembly @standing, N'{prefix}standing';
            EXEC sys.sp_add_trusted_assembly @gone, N'{prefix}gone';
            """))
        {
            await leave.ExecuteNonQueryAsync(token);
        }

        Assert.Equal([prefix + "standing"], await server.DropLeftoversAsync(prefix, TimeSpan.FromDays(1)));
        Assert.Equal("1 databases, 2 trusted", await LeftAsync());

        Assert.Empty(await server.DropLeftoversAsync(prefix, TimeSpan.Zero));
        Assert.Equal("0 databases, 0 trusted", await LeftAsync());

        async Task<string> LeftAsync()
        {
            await using var count = session.Command($"""
                SELECT CONCAT((SELECT COUNT(*) FROM sys.databases WHERE LEFT(name, {prefix.Length}) = N'{prefix}'), ' databases, ',
                    (SELECT COUNT(*) FROM sys.trusted_assemblies WHERE LEFT(description, {prefix.Length}) = N'{prefix}'), ' trusted');
                """);
            return Convert.ToString(await count.ExecuteScalarAsync(token), CultureInfo.InvariantCulture)!;
        }
    }
}
