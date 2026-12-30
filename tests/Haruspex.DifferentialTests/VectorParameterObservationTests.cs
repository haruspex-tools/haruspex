using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Zod;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a procedure's <c>vector(n)</c> parameter takes, at every compatibility level from 100, sent through the mssql driver the
/// emit-check package pins and written into the call itself: the text of a JSON array of exactly n numbers, each rounded to the
/// nearest <c>real</c>, and nothing else. Levels 100 to 120 refuse an item whose double is past real's greatest, where 130 and
/// above round it to that. Decisions 0188 and 0231 rest on these. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
/// <remarks>
/// Each test sets the level in a batch of its own before anything is made or sent: a batch that changes the level goes on
/// compiling at the old one, and so does dynamic SQL inside it, so a probe that sets it in the same batch sees no difference.
/// </remarks>
public class VectorParameterObservationTests(SqlServerFixture server)
{
    private const string Probe = "CREATE PROCEDURE dbo.obs_vp @probe vector(3) AS SELECT CAST(@probe AS varchar(max)) AS v;";

    private static readonly IReadOnlyList<int> Levels = HaruspexConfig.CompatibilityLevels;

    /// <summary>A JavaScript array of three numbers, as a caller might try to send a vector.</summary>
    private static readonly int[] OneTwoThree = [1, 2, 3];

    /// <summary>An array of one number, as a vector's item.</summary>
    private static readonly double[] One = [1d];

    /// <summary>
    /// The errors with which the server refuses a vector's text: dimensions (13671 for more than 1998 items, the most any vector has),
    /// JSON, an item, and an item past real's range.
    /// </summary>
    private static readonly int[] Refusals = [42204, 13671, 13609, 13670, 42241];

    /// <summary>Runs <paramref name="calls"/> in a database of the test's own at compatibility <paramref name="level"/>, after <paramref name="committed"/>.</summary>
    private async Task<IReadOnlyList<MssqlDriver.Response>> AtLevel(int level, string? module, string[] committed, string[] setup, IReadOnlyList<MssqlDriver.Call> calls)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
        foreach (var batch in committed)
            await scratch.ExecuteAsync(batch, token);
        // Without a transaction: a refused vector dooms one (observed), which would end every call after it.
        return await MssqlDriver.RunAsync(server, module, setup, calls, token, committed: scratch, transaction: false);
    }

    /// <summary>The first row's <c>v</c>, or the error: the server's number, or the driver's code for one it raised itself.</summary>
    private static string Outcome(MssqlDriver.Response response) => response.Error is { } error
        ? error.Number?.ToString(CultureInfo.InvariantCulture) ?? error.Code ?? error.Message
        : response.Recordsets.Count == 0 || response.Recordsets[0].Rows.Count == 0 ? "no rows"
        : response.Recordsets[0].Rows[0].GetProperty("v") is { ValueKind: System.Text.Json.JsonValueKind.Null } ? "null"
        : response.Recordsets[0].Rows[0].GetProperty("v").ToString();

    private static MssqlDriver.Typed Typed(string type, object? value, params object[] args) => new(type, value, args.Length == 0 ? null : args);

    /// <summary>
    /// Each text, with what the server makes of it: the vector's own text when it takes it, otherwise the error. Sent as <c>nvarchar(max)</c>
    /// and <c>varchar(max)</c> through the driver, and written as an <c>N''</c> and a <c>''</c> literal in the call, all alike.
    /// </summary>
    private static readonly (string Text, string Outcome)[] Texts =
    [
        ("[1,2,3]", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"),
        (" [ 1 , 2 , 3 ] ", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"),
        ("\t[1,\n2,\r\n3]\t", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"),
        ("[ -1 , -2 , -3 ]", "[-1.0000000e+000,-2.0000000e+000,-3.0000000e+000]"),

        // Dimensions.
        ("[1,2]", "42204"), ("[1,2,3,4]", "42204"),

        // Not an array of numbers.
        ("[]", "13670"), ("null", "13670"), ("1", "13670"), ("\"[1,2,3]\"", "13670"), ("{\"a\":1}", "13670"),
        ("[null,1,1]", "13670"), ("[1,2,null]", "13670"), ("[\"1\",2,3]", "13670"), ("[true,1,1]", "13670"), ("[{},1,1]", "13670"),
        ("[[1],2,3]", "13670"), ("[[1,2,3]]", "13670"),

        // Not JSON, NaN and the infinities among it.
        ("", "13609"), (" ", "13609"), ("[NaN,1,1]", "13609"), ("[Infinity,1,1]", "13609"), ("[-Infinity,1,1]", "13609"),
        ("[1,2,3,]", "13609"), ("[1,2,3] x", "13609"), ("[1,2,3][1]", "13609"), ("[+1,2,3]", "13609"), ("[.5,2,3]", "13609"),
        ("[1.,2,3]", "13609"), ("[01,2,3]", "13609"), ("[0x10,2,3]", "13609"), ("[1,2,3", "13609"), ("[1 2 3]", "13609"),
        ("[1e,2,3]", "13609"), ("[1e+,2,3]", "13609"), ("[-,2,3]", "13609"), ("[1,,3]", "13609"), ("[,1,2,3]", "13609"),
        ("[١,2,3]", "13609"),

        // Past real's range: a number whose double rounds to an infinite real. 2^128 - 2^103 - 2^75 is the greatest double
        // it keeps, and 2^128 - 2^103 the least it doesn't, the midpoint between real's largest and 2^128, which rounds to even.
        ("[1e39,1,1]", "42241"), ("[-1e39,1,1]", "42241"), ("[1.7976931348623157e+308,1,1]", "42241"), ("[1e400,1,1]", "42241"),
        ("[1234567890123456789012345678901234567890,1,1]", "42241"),
        ("[3.4028234663852886e+38,1,1]", "[3.4028235e+038,1.0000000e+000,1.0000000e+000]"),
        ("[340282346638528859811704183484516925441,1,1]", "[3.4028235e+038,1.0000000e+000,1.0000000e+000]"),
        ("[3.402823466385289e+38,1,1]", "[3.4028235e+038,1.0000000e+000,1.0000000e+000]"),
        ("[3.4028235677973362e+38,1,1]", "[3.4028235e+038,1.0000000e+000,1.0000000e+000]"),
        ("[-3.4028235677973362e+38,1,1]", "[-3.4028235e+038,1.0000000e+000,1.0000000e+000]"),
        ("[3.4028235677973366e+38,1,1]", "42241"), ("[-3.4028235677973366e+38,1,1]", "42241"), ("[3.4028236e38,1,1]", "42241"),

        // More precision than real's is rounded to the nearest, ties to even, never refused; so is an exponent's every form.
        ("[0.1,0.2,0.3]", "[1.0000000e-001,2.0000000e-001,3.0000001e-001]"),
        ("[16777217,16777219,16777221]", "[1.6777216e+007,1.6777220e+007,1.6777220e+007]"),
        ("[0.1000000000000000055511151231257827021181583404541015625,1,1]", "[1.0000000e-001,1.0000000e+000,1.0000000e+000]"),
        ("[123456789012345678901234567890,1,1]", "[1.2345679e+029,1.0000000e+000,1.0000000e+000]"),
        ("[1e2,1E2,1e+2]", "[1.0000000e+002,1.0000000e+002,1.0000000e+002]"),
        ("[1e-2,1.5e-7,-0]", "[9.9999998e-003,1.5000001e-007,0.0000000e+000]"),
        ("[0e0,-0.0,0.0e-0]", "[0.0000000e+000,0.0000000e+000,0.0000000e+000]"),

        // Too small for real is 0, never refused: half the least real above 0 rounds to even, which is 0, and the next double up doesn't.
        ("[5e-324,1e-50,-1e-50]", "[0.0000000e+000,0.0000000e+000,0.0000000e+000]"),
        ("[7.006492321624085e-46,7.006492321624087e-46,1.4e-45]", "[0.0000000e+000,1.4012985e-045,1.4012985e-045]"),
    ];

    /// <summary>
    /// What levels 100 to 120 make of a text otherwise: a number whose double is past real's greatest, 2^128 - 2^104, is refused,
    /// the next double up included, where 130 and above round it to real's greatest; and the least subnormal real is 0.
    /// </summary>
    private static readonly Dictionary<string, string> Below130 = new(StringComparer.Ordinal)
    {
        ["[3.402823466385289e+38,1,1]"] = "42241",
        ["[3.4028235677973362e+38,1,1]"] = "42241",
        ["[-3.4028235677973362e+38,1,1]"] = "42241",
        ["[7.006492321624085e-46,7.006492321624087e-46,1.4e-45]"] = "[0.0000000e+000,0.0000000e+000,0.0000000e+000]",
    };

    /// <summary>What the server makes of <paramref name="text"/> at <paramref name="level"/>, from the tables above.</summary>
    private static string Expected(int level, string text, string outcome) =>
        level < 130 && Below130.TryGetValue(text, out var below) ? below : outcome;

    [Fact]
    public async Task A_vector_parameter_takes_the_text_of_its_dimensions_numbers_rounding_each_to_a_real_and_refuses_the_rest()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        foreach (var level in Levels)
        {
            var calls = Texts.SelectMany(t => new MssqlDriver.Call[]
            {
                new($"{t.Text} nvarchar(max)", false, Procedure: "dbo.obs_vp", Parameters: new Dictionary<string, object?> { ["probe"] = Typed("NVarChar", t.Text, "MAX") }),
                new($"{t.Text} varchar(max)", false, Procedure: "dbo.obs_vp", Parameters: new Dictionary<string, object?> { ["probe"] = Typed("VarChar", t.Text, "MAX") }),
                new($"{t.Text} N''", false, Batch: $"EXEC dbo.obs_vp @probe = N'{t.Text.Replace("'", "''", StringComparison.Ordinal)}';"),
                new($"{t.Text} ''", false, Batch: $"EXEC dbo.obs_vp @probe = '{t.Text.Replace("'", "''", StringComparison.Ordinal)}';"),
            }).ToList();

            var responses = await AtLevel(level, null, [Probe], [], calls);

            var outcomes = responses.Chunk(4).Select(r => r.Select(Outcome).Distinct(StringComparer.Ordinal).ToList()).ToList();
            Assert.Equal(
                Texts.Select(t => $"{level} {t.Text}: {Expected(level, t.Text, t.Outcome)}"),
                outcomes.Zip(Texts, (o, t) => $"{level} {t.Text}: {string.Join(" | ", o)}"));
        }
    }

    [Fact]
    public async Task The_driver_sends_a_vector_only_as_text_of_a_string_type_long_enough_to_hold_it()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        const string Text = "[1,2,3]";
        const string Taken = "[1.0000000e+000,2.0000000e+000,3.0000000e+000]";
        (string Name, object? Value, string Outcome)[] sent =
        [
            ("a string, untyped", Text, Taken),
            ("a JavaScript array, untyped", OneTwoThree, "EPARAM"),
            ("a Float32Array, untyped", new MssqlDriver.Float32ArrayValue([1, 2, 3]), "EPARAM"),
            ("a JavaScript array as nvarchar(max)", Typed("NVarChar", OneTwoThree, "MAX"), "EPARAM"),
            ("a Float32Array as nvarchar(max)", Typed("NVarChar", new MssqlDriver.Float32ArrayValue([1, 2, 3]), "MAX"), "EPARAM"),
            ("NULL as nvarchar(max)", Typed("NVarChar", null, "MAX"), "null"),
            ("NULL as varchar(max)", Typed("VarChar", null, "MAX"), "null"),
            ("NULL, untyped", null, "null"),
            ("nvarchar(4000)", Typed("NVarChar", Text, 4000), Taken),
            ("nvarchar(7), its length", Typed("NVarChar", Text, 7), Taken),
            ("nvarchar(5), shorter", Typed("NVarChar", Text, 5), "8016"),
            ("varchar(8000)", Typed("VarChar", Text, 8000), Taken),
            ("varchar(5), shorter", Typed("VarChar", Text, 5), "8016"),
            ("nchar(20)", Typed("NChar", Text, 20), Taken),
            ("char(20)", Typed("Char", Text, 20), Taken),
            ("ntext", Typed("NText", Text), Taken),
            ("text", Typed("Text", Text), "206"),
            ("xml", Typed("Xml", Text), Taken),
            ("varbinary(max)", Typed("VarBinary", new MssqlDriver.BytesValue(Convert.ToBase64String("[1,2,3]"u8)), "MAX"), "206"),
            ("float", Typed("Float", 1), "206"),
        ];

        foreach (var level in Levels)
        {
            var responses = await AtLevel(level, null, [Probe], [], [.. sent.Select(s => new MssqlDriver.Call(s.Name, false, Procedure: "dbo.obs_vp", Parameters: new Dictionary<string, object?> { ["probe"] = s.Value }))]);

            Assert.Equal(sent.Select(s => $"{level} {s.Name}: {s.Outcome}"), responses.Zip(sent, (r, s) => $"{level} {s.Name}: {Outcome(r)}"));
        }
    }

    [Fact]
    public async Task A_vector_default_is_checked_only_when_the_call_leaves_it_out_and_an_output_one_comes_back_as_text()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        const string Defaults = """
            CREATE PROCEDURE dbo.obs_vp_default @probe vector(3) = '[1,2,3]' AS SELECT CAST(@probe AS varchar(max)) AS v;
            GO
            CREATE PROCEDURE dbo.obs_vp_null @probe vector(3) = NULL AS SELECT CAST(@probe AS varchar(max)) AS v;
            GO
            CREATE PROCEDURE dbo.obs_vp_bad @probe vector(3) = '[1,2]' AS SELECT CAST(@probe AS varchar(max)) AS v;
            GO
            CREATE PROCEDURE dbo.obs_vp_out @probe vector(3) OUTPUT AS SET @probe = '[4,5,6]';
            """;
        foreach (var level in Levels)
        {
            // Every CREATE succeeds, the bad default's too: the server reads a default only for a call that leaves it out.
            var responses = await AtLevel(level, null, [.. Defaults.Split("GO", StringSplitOptions.TrimEntries)], [],
            [
                new("default", false, Procedure: "dbo.obs_vp_default"),
                new("null default", false, Procedure: "dbo.obs_vp_null"),
                new("bad default", false, Procedure: "dbo.obs_vp_bad"),
                new("bad default, sent", false, Procedure: "dbo.obs_vp_bad", Parameters: new Dictionary<string, object?> { ["probe"] = Typed("NVarChar", "[1,2,3]", "MAX") }),
                new("output", false, Procedure: "dbo.obs_vp_out", Parameters: new Dictionary<string, object?> { ["probe"] = new MssqlDriver.OutputValue(new("NVarChar", ["MAX"])) }),
            ]);

            Assert.Equal(
                [$"{level} [1.0000000e+000,2.0000000e+000,3.0000000e+000]", $"{level} null", $"{level} 42204", $"{level} [1.0000000e+000,2.0000000e+000,3.0000000e+000]", $"{level} no rows"],
                responses.Select(r => $"{level} {Outcome(r)}"));
            Assert.Equal("[4.0000000e+000,5.0000000e+000,6.0000000e+000]", responses[4].Output!.Value.GetProperty("probe").GetString());
        }
    }

    [Fact]
    public async Task No_alias_type_is_made_of_a_vector_and_a_table_type_s_vector_column_takes_text_with_the_same_refusals()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        const string Rows = "CREATE TYPE dbo.obs_vp_rows AS TABLE (id int NOT NULL, v vector(3) NULL);";
        const string Read = "CREATE PROCEDURE dbo.obs_vp_tvp @rows dbo.obs_vp_rows READONLY AS SELECT (SELECT id, CAST(v AS varchar(max)) AS v FROM @rows FOR JSON PATH) AS v;";
        static MssqlDriver.TableValue Table(string type, params object?[] values) =>
            new(new("dbo", "obs_vp_rows", [new("id", "Int"), new("v", type, ["MAX"])], [.. values.Select(v => (IReadOnlyList<object?>)[1, v])]));

        (string Name, object? Value, string Outcome)[] rows =
        [
            ("nvarchar(max)", Table("NVarChar", "[1,2,3]"), """[{"id":1,"v":"[1.0000000e+000,2.0000000e+000,3.0000000e+000]"}]"""),
            ("varchar(max)", Table("VarChar", "[1,2,3]"), """[{"id":1,"v":"[1.0000000e+000,2.0000000e+000,3.0000000e+000]"}]"""),
            ("null", Table("NVarChar", [null]), """[{"id":1}]"""),
            ("real's greatest", Table("NVarChar", "[3.4028234663852886e+38,1,1]"), """[{"id":1,"v":"[3.4028235e+038,1.0000000e+000,1.0000000e+000]"}]"""),
            ("greatest", Table("NVarChar", "[3.4028235677973362e+38,1,1]"), """[{"id":1,"v":"[3.4028235e+038,1.0000000e+000,1.0000000e+000]"}]"""),
            ("dimensions", Table("NVarChar", "[1,2]"), "42204"),
            ("not JSON", Table("NVarChar", "[NaN,1,1]"), "13609"),
            ("an item", Table("NVarChar", "[null,1,1]"), "13670"),
            ("past real", Table("NVarChar", "[3.4028235677973366e+38,1,1]"), "42241"),
        ];

        foreach (var level in Levels)
        {
            var responses = await AtLevel(level, null, [Rows], [Read],
            [
                new("alias", false, Batch: "CREATE TYPE dbo.obs_vp_embedding FROM vector(3);"),
                .. rows.Select(r => new MssqlDriver.Call(r.Name, false, Procedure: "dbo.obs_vp_tvp", Parameters: new Dictionary<string, object?> { ["rows"] = r.Value })),
            ]);

            // A row the type refuses fails with the scalar's error, then 8061, which the driver raises as its own.
            Assert.Equal("42212", Outcome(responses[0]));
            Assert.Equal(
                rows.Select(r => $"{level} {r.Name}: {(level < 130 && r.Name == "greatest" ? "42241" : r.Outcome)}"),
                responses.Skip(1).Zip(rows, (response, r) => $"{level} {r.Name}: {(response.Error is { Preceding: [var first, 8061] } ? first.ToString(CultureInfo.InvariantCulture) : Outcome(response))}"));
        }
    }

    [Fact]
    public async Task The_generated_schema_refuses_exactly_what_the_server_refuses_of_the_text_json_stringify_writes()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        // Each value is parsed by the generated parameters' schema and sent as the generated function sends it, JSON.stringify's
        // text as nvarchar(max), whatever the schema said: the schema accepts it exactly when the server takes it. The schema is
        // generated from a project that states the level the database is at.
        const string Probes = """
            CREATE PROCEDURE dbo.obs_vp_three @probe vector(3) AS SELECT CAST(@probe AS varchar(max)) AS v;
            GO
            CREATE PROCEDURE dbo.obs_vp_most @probe vector(1998) AS SELECT DATALENGTH(@probe) AS v;
            """;
        var procedures = Probes.Split("GO", StringSplitOptions.TrimEntries);

        const double Kept = 340282356779733623858607532500980858880d;
        const double Next = 340282356779733661637539395458142568448d;
        var nan = new MssqlDriver.JsValue("NaN");
        var values = new List<(string Name, string Procedure, object?[] Value)>
        {
            ("three", "three", [1d, 2d, 3d]),
            ("two", "three", [1d, 2d]),
            ("four", "three", [1d, 2d, 3d, 4d]),
            ("none", "three", []),
            ("NaN", "three", [nan, 1d, 1d]),
            ("Infinity", "three", [new MssqlDriver.JsValue("Infinity"), 1d, 1d]),
            ("-Infinity", "three", [new MssqlDriver.JsValue("-Infinity"), 1d, 1d]),
            ("-0", "three", [new MssqlDriver.JsValue("-0"), 0d, 0d]),
            ("null item", "three", [null, 1d, 1d]),
            ("string item", "three", ["1", 2d, 3d]),
            ("boolean item", "three", [true, 2d, 3d]),
            ("array item", "three", [One, 2d, 3d]),
            ("greatest", "three", [Kept, -Kept, 0d]),
            ("next", "three", [Next, 0d, 0d]),
            ("-next", "three", [-Next, 0d, 0d]),
            ("real's largest", "three", [3.4028234663852886e38, -3.4028234663852886e38, 0d]),
            ("past real's largest", "three", [3.402823466385289e38, 0d, 0d]),
            ("double's largest", "three", [double.MaxValue, 0d, 0d]),
            ("below real", "three", [double.Epsilon, 7.006492321624085e-46, 7.006492321624087e-46]),
            ("precision", "three", [0.1, 16777217d, 1.0000001192092896]),
            ("exponents", "three", [1e21, 1e-7, -1.5e-300]),
        };

        // 1998 items, each a number JSON.stringify writes at its longest (24 characters), and one more than 1998, which is 13671.
        var longest = Enumerable.Range(1, 1998).Select(i => (object?)(-1.2345678901234567e-30 * i)).ToArray();
        values.Add(("most, longest", "most", longest));
        values.Add(("most, one more", "most", [.. longest, 1d]));

        // Seeded, so a failure is the same every run: across real's whole range of exponents, and close to each edge of it.
#pragma warning disable CA5394 // A seeded Random gives the same sample on every run, which is the point; nothing here is secret.
        var random = new Random(188);
        for (var i = 0; i < 400; i++)
        {
            var x = (i % 4) switch
            {
                0 => ((random.NextDouble() * 2) - 1) * Math.Pow(10, random.Next(-50, 40)),
                1 => Kept * (1 + ((random.NextDouble() - 0.5) * 2e-7)) * (random.Next(2) == 0 ? 1 : -1),
                2 => 1.401298464324817e-45 * random.NextDouble() * 4 * (random.Next(2) == 0 ? 1 : -1),
                _ => BitConverter.Int64BitsToDouble(random.NextInt64(0, 0x7FF0000000000000)) * (random.Next(2) == 0 ? 1 : -1),
            };
            values.Add(($"random {i}", "three", [x, 0d, 0d]));
        }
#pragma warning restore CA5394

        foreach (var level in Levels)
        {
            var module = ZodEmitter.Emit(InferProcedure.InferAtLevel(level, [.. procedures.Select((p, i) => ($"p{i}.sql", p))])).Expected();
            var responses = await AtLevel(level, module, [], procedures, [.. values.Select(v => new MssqlDriver.Call(
                v.Name,
                false,
                Procedure: $"dbo.obs_vp_{v.Procedure}",
                Parameters: new Dictionary<string, object?> { ["probe"] = Typed("NVarChar", new MssqlDriver.StringifiedValue(v.Value), "MAX") },
                Accepts: v.Procedure == "three" ? "ObsVpThreeParamsSchema" : "ObsVpMostParamsSchema"))]);

            // Every refusal is one of the server's own for a vector's text, and the schema's verdict is the server's on every value.
            Assert.All(responses, r => Assert.True(r.Error is null || (r.Error.Number is { } n && Refusals.Contains(n)), $"{level} {r.Name}: {r.Error?.Message}"));
            Assert.Equal(
                responses.Select(r => $"{level} {r.Name}: {(r.Error is null ? "taken" : "refused")}"),
                responses.Select(r => $"{level} {r.Name}: {(r.Accepted == true ? "taken" : "refused")}"));
            Assert.Equal(13671, responses.Single(r => r.Name == "most, one more").Error?.Number);
            Assert.Equal(
                level < 130
                    ? ["three", "-0", "real's largest", "below real", "precision", "exponents", "most, longest"]
                    : ["three", "-0", "greatest", "real's largest", "past real's largest", "below real", "precision", "exponents", "most, longest"],
                responses.Where(r => r.Error is null && !r.Name.StartsWith("random", StringComparison.Ordinal)).Select(r => r.Name));
        }
    }
}
