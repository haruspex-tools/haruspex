using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A decimal of more than 15 digits, or a <c>money</c>, through the generated functions where a procedure sets it and where a query
/// file takes it. That every value arrives and comes back is <see cref="SentDecimalAgreementTests"/>'.
/// Why: docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md.
/// </summary>
public partial class MssqlFunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wide_decimal_or_money_a_procedure_sets_comes_back_as_a_number_null_as_null_and_one_left_out_not_at_all(bool valibot)
    {
        // The ends of money among them, which the result's schema takes at their nearest doubles.
        const string Settle = """
            CREATE PROCEDURE outlet.settle @which int, @rate decimal(38,30) OUTPUT, @total money OUTPUT, @spare money = NULL OUTPUT AS
            SELECT @rate = CASE @which WHEN 1 THEN 0.1 WHEN 2 THEN -99999999.999999999999999999999999999999 WHEN 3 THEN 0.000000000000000000000000000001 END,
                   @total = CASE @which WHEN 1 THEN 7827744917143.57 WHEN 2 THEN 922337203685477.5807 WHEN 3 THEN -922337203685477.5808 END;
            """;
        static GeneratedFunctions.Call Which(int which, params (string, object?)[] more) =>
            new($"which {which}", "settle", Params([("which", which), ("rate", 0.5), ("total", 0.5), .. more]));

        var responses = await RunWithTypes(valibot, [], [Settle], Which(0), Which(1), Which(2), Which(3), Which(0, ("spare", 16490866010707.646)), Which(0, ("spare", null)));

        Assert.Equal(
            [
                """{"rate":null,"total":null}""",
                """{"rate":0.1,"total":7827744917143.57}""",
                """{"rate":-100000000,"total":922337203685477.6}""",
                """{"rate":1e-30,"total":-922337203685477.6}""",
                """{"rate":null,"total":null,"spare":16490866010707.646}""",
                """{"rate":null,"total":null,"spare":null}""",
            ],
            responses.Select(r => r.Error?.ToString() ?? JsonSerializer.Serialize(r.Value!.Value.GetProperty("output"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Json_text_beside_a_wide_decimal_is_checked_and_the_decimal_still_sent_as_its_text(bool valibot)
    {
        // As parameters and as a row's columns: the check of the text
        // (docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md) and the sending of the
        // decimals must not displace one another.
        const string TariffRows = "CREATE TYPE outlet.tariff_rows AS TABLE (attrs json NOT NULL, rate decimal(38,30) NOT NULL, price money NOT NULL);";
        const string SendTariffs = """
            CREATE PROCEDURE outlet.send_tariffs @attrs json, @rate decimal(38,30), @rows outlet.tariff_rows READONLY AS
            SELECT CAST(@attrs AS nvarchar(max)) AS attrs, CONVERT(varchar(60), @rate) AS rate,
                   CAST(r.attrs AS nvarchar(max)) AS row_attrs, CONVERT(varchar(60), r.rate) AS row_rate, CONVERT(varchar(60), r.price, 2) AS row_price
            FROM @rows AS r;
            """;
        static Dictionary<string, object?> Sent(string attrs, double rate) => Params(
            ("attrs", attrs), ("rate", rate), ("rows", new[] { Params(("attrs", attrs), ("rate", rate), ("price", 7827744917143.57)) }));

        var responses = await RunWithTypes(
            valibot,
            [TariffRows],
            [SendTariffs],
            new GeneratedFunctions.Call("taken", "sendTariffs", Sent("""{"zone":4}""", 0.1)),
            new GeneratedFunctions.Call("refused", "sendTariffs", Sent("""{"zone":""", 100000000), Db: "untouchable"));

        Assert.Null(responses[0].Error);
        Assert.Equal(
            ["""{"zone":4}""", "0.100000000000000000000000000000", """{"zone":4}""", "0.100000000000000000000000000000", "7827744917143.5700"],
            Assert.Single(responses[0].Value!.Value.EnumerateArray()).EnumerateObject().Select(p => p.Value.GetString()));
        Assert.Equal("HaruspexParameterError", responses[1].Error!.Name);
        Assert.Equal(["attrs", "rate", "rows.0.attrs", "rows.0.rate"], responses[1].Error!.Issues.Select(i => string.Join('.', i.Path)).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_query_file_s_wide_decimal_and_money_arrive_as_they_are_written()
    {
        // Sent as text to a parameter sp_executesql declares as its own type.
        var module = Queries(("sql/rates.sql", "-- @param @rate decimal(38,30)\n-- @param @price money\nSELECT CONVERT(varchar(60), @rate) AS rate, CONVERT(varchar(60), @price, 2) AS price;"));

        var response = Assert.Single(await RunQueries(module, new GeneratedFunctions.Call("call", "rates", Params(("rate", 0.1), ("price", 7827744917143.57)))));

        Assert.Null(response.Error);
        Assert.Equal("""[{"rate":"0.100000000000000000000000000000","price":"7827744917143.5700"}]""", JsonSerializer.Serialize(response.Value));
    }
}
