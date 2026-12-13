using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A decimal or money value through the generated functions, over either schema library: one with more places than its type keeps,
/// which the server rounds without an error, is refused before anything is sent, however small the place beside the value, and the
/// values on the step nearest it arrive as they were sent. As a parameter, an <c>OUTPUT</c> parameter's input, a
/// table-valued parameter's column, or JSON a procedure reads with <c>OPENJSON … WITH</c>. Why: docs/decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md.
/// </summary>
public partial class MssqlFunctionTests
{
    /// <summary>Each value the server rounds and Zod's <c>.multipleOf</c> takes by its tolerance, the key it is sent as, and its neighbours on the step.</summary>
    private static readonly (string Key, double Refused, (double Sent, string Kept)[] Neighbours)[] Rounded =
    [
        ("fee", 1e-46, [(0, "0.00"), (0.01, "0.01")]),
        ("fee", 1.0500000000000003, [(1.05, "1.05"), (1.06, "1.06")]),
        ("rate", 2390270291.3619576, [(2390270291.361957, "2390270291.361957"), (2390270291.361958, "2390270291.361958")]),
        ("price", 18327737855.72499, [(18327737855.7249, "18327737855.7249"), (18327737855.725, "18327737855.7250")]),
        ("tip", 1.0500000000000003, [(1.05, "1.0500"), (1.0501, "1.0501")]),
    ];

    private static readonly string[] Charged = ["fee", "rate", "price", "tip"];

    private const string Columns = "fee decimal(5,2) NULL, rate decimal(18,6) NULL, price money NULL, tip smallmoney NULL";

    private const string Texts = "SELECT CONVERT(varchar(40), fee) AS fee, CONVERT(varchar(40), rate) AS rate, CONVERT(varchar(40), price, 2) AS price, CONVERT(varchar(40), tip, 2) AS tip";

    private const string ChargeList = $"CREATE TYPE outlet.charge_list AS TABLE ({Columns});";

    private const string TakeCharge = $"""
        CREATE PROCEDURE outlet.take_charge @fee decimal(5,2), @rate decimal(18,6), @price money, @tip smallmoney AS
        {Texts} FROM (SELECT @fee AS fee, @rate AS rate, @price AS price, @tip AS tip) AS c;
        """;

    // It changes none of them, so what it selects is what each held when the call began.
    private const string KeepCharge = $"""
        CREATE PROCEDURE outlet.keep_charge @fee decimal(5,2) OUTPUT, @rate decimal(18,6) OUTPUT, @price money OUTPUT, @tip smallmoney OUTPUT AS
        {Texts} FROM (SELECT @fee AS fee, @rate AS rate, @price AS price, @tip AS tip) AS c;
        """;

    private const string TakeCharges = $"CREATE PROCEDURE outlet.take_charges @charges outlet.charge_list READONLY AS {Texts} FROM @charges;";

    private const string ReadCharge = $"""
        CREATE PROCEDURE outlet.read_charge @charge nvarchar(max) AS
        {Texts} FROM OPENJSON(@charge) WITH (fee decimal(5,2), rate decimal(18,6), price money, tip smallmoney);
        """;

    private static Dictionary<string, object?> Charge(string key, double value) => Charged.ToDictionary(c => c, c => c == key ? (object?)value : null);

    /// <summary>A charge of one value alone, as JSON a caller passes: a key left out is read as NULL.</summary>
    private static Dictionary<string, object?> Alone(string key, double value) => Params((key, value));

    /// <summary>The call that passes a charge of one value as a parameter each, as an <c>OUTPUT</c> parameter each, as a table type's row, or as JSON.</summary>
    private static GeneratedFunctions.Call Charging(string how, string key, double value, string db) => how switch
    {
        "scalar" => new($"{how} {key} {value}", "takeCharge", Charge(key, value), Db: db),
        "output" => new($"{how} {key} {value}", "keepCharge", Charge(key, value), Db: db),
        "table" => new($"{how} {key} {value}", "takeCharges", Params(("charges", new[] { Charge(key, value) })), Db: db),
        _ => new($"{how} {key} {value}", "readCharge", Params(("charge", Alone(key, value))), Db: db),
    };

    [Theory]
    [InlineData("zod", "scalar", "")]
    [InlineData("zod", "output", "")]
    [InlineData("zod", "table", "charges.0.")]
    [InlineData("zod", "json", "charge.")]
    [InlineData("valibot", "scalar", "")]
    [InlineData("valibot", "output", "")]
    [InlineData("valibot", "table", "charges.0.")]
    [InlineData("valibot", "json", "charge.")]
    public async Task A_decimal_the_server_would_round_is_refused_before_anything_is_sent_and_its_neighbours_arrive(string library, string how, string path)
    {
        var refused = Rounded.Select(r => Charging(how, r.Key, r.Refused, "untouchable")).ToList();
        var taken = Rounded.SelectMany(r => r.Neighbours.Select(n => (Call: Charging(how, r.Key, n.Sent, "transaction"), r.Key, n.Kept))).ToList();

        var responses = await RunWithTypes(library == "valibot", [ChargeList], [TakeCharge, KeepCharge, TakeCharges, ReadCharge], [.. refused, .. taken.Select(t => t.Call)]);

        Assert.Equal(
            Rounded.Select(r => $"{path}{r.Key}: HaruspexParameterError"),
            responses.Take(refused.Count).Select(r => $"{string.Join(".", r.Error?.Issues is [var first, ..] ? first.Path : [])}: {r.Error?.Name ?? $"{r.Name} was sent"}"));
        Assert.Equal(
            taken.Select(t => $"{t.Call.Name}: {t.Kept}"),
            responses.Skip(refused.Count).Zip(taken).Select(p => $"{p.First.Name}: {p.First.Error?.ToString() ?? Rows(p.First.Value!.Value)[0].GetProperty(p.Second.Key).GetString()}"));

        // A function of a procedure with OUTPUT parameters returns its rows beside what they hold.
        static JsonElement Rows(JsonElement value) => value.ValueKind == JsonValueKind.Object ? value.GetProperty("result") : value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_modules_that_share_a_table_type_each_hold_its_decimals_to_their_places(bool valibot)
    {
        // The row's schema is in the shared file, so the helper its step calls must be there too.
        const string Post = "CREATE PROCEDURE outpost.post_charges @charges outlet.charge_list READONLY AS SELECT COUNT(*) AS posted FROM @charges;";
        var document = InferProcedure.Infer("*.*", ("schemas.sql", "CREATE SCHEMA outlet;\nGO\nCREATE SCHEMA outpost;"), ("type.sql", ChargeList), ("take.sql", TakeCharges), ("post.sql", Post));
        var modules = IrModules.Of(document, document.Objects.ToDictionary(o => o.Id, o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var batch in (string[])["CREATE SCHEMA outlet;", "CREATE SCHEMA outpost;", ChargeList])
            await database.ExecuteAsync(batch, token);

        static Dictionary<string, object?> Of(double fee) => Params(("charges", new[] { Charge("fee", fee) }));
        var responses = await GeneratedFunctions.RunAsync(
            server,
            document,
            [TakeCharges, Post],
            [
                new GeneratedFunctions.Call("taken", "takeCharges", Of(1.05)),
                new GeneratedFunctions.Call("posted", "postCharges", Of(1.05)),
                new GeneratedFunctions.Call("not taken", "takeCharges", Of(1.0500000000000003), Db: "untouchable"),
                new GeneratedFunctions.Call("not posted", "postCharges", Of(1.0500000000000003), Db: "untouchable"),
            ],
            token,
            modules: modules,
            committed: database,
            valibot: valibot);

        Assert.Equal(
            ["taken: kept", "posted: kept", "not taken: HaruspexParameterError", "not posted: HaruspexParameterError"],
            responses.Select(r => $"{r.Name}: {r.Error?.Name ?? "kept"}"));
    }
}
