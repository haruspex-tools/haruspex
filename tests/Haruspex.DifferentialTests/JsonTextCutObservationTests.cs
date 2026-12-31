using System.Data;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// JSON text is cut or changed without an error where an expression converts it: a <c>varchar</c> of over 4000 characters beside a
/// national string, none of them of max, to 4000; ISNULL's second argument to its first's length and code page, where U+FF02 becomes a
/// quotation mark. What haruspex claims of each form of <see cref="LongJson"/> holds of what the server returns, and its type is the
/// server's. Observed the same at levels 130 and 170 on SQL Server 2025 RTM-CU10.
/// </summary>
public class JsonTextCutObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task What_haruspex_claims_of_long_json_holds_of_what_the_server_returns()
    {
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var forms = LongJson.Forms.Keys.Where(f => server.HasAllIn(LongJson.Procedure(f))).ToList();
        foreach (var batch in (string[])[LongJson.Table, LongJson.Rows, .. forms.Select(LongJson.Procedure)])
            await scratch.ExecuteAsync(batch, token);

        await using var session = await scratch.SessionAsync(token);
        foreach (var form in forms)
        {
            var name = $"dbo.{form}";
            var observed = await ProcedureRunner.RunAsync(session, new ProcedureRun(name, "none", name, LongJson.TakesParameter(form) ? new() { ["@p"] = new RunArgument(LongJson.Argument, SqlDbType.VarChar, 100) } : new Dictionary<string, RunArgument>()));
            var ir = LongJson.Infer(form);
            var value = form.StartsWith("json_", StringComparison.Ordinal);
            var kept = value || form.EndsWith("_kept", StringComparison.Ordinal);
            if (!value)
                Assert.Equal(form.StartsWith("query_", StringComparison.Ordinal) && !kept && form != "query_insert", ir.Unknowns.Count > 0);
            Assert.True(observed.Sum(r => r.Rows.Count) > 1, $"{name} returned fewer than two rows, so checks too little.");
            Assert.Empty(IrValidator.Validate(ir, name, observed).Violations);

            // The forms not claimed as JSON do return text that isn't, so each is worth its place.
            var broken = observed.SelectMany(r => r.Rows).Select(r => r[0]).OfType<string>().Any(v => !IsJson(v));
            Assert.True(broken != kept, $"{name}: broken is {broken}.");

            // The type, where the server describes it (it doesn't of a procedure over a temporary table).
            await using var describe = session.Command($"SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(N'EXEC {name}', NULL, 0) WHERE error_number IS NULL;");
            if (await describe.ExecuteScalarAsync(token) is string type && IrNavigation.Field(ir, "v").Type is IrScalar scalar)
                Assert.Equal(type, scalar.Sql);
        }
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var parsed = System.Text.Json.JsonDocument.Parse(text);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
