using System.Data;
using System.Data.Common;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Zod;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a table type's <c>json</c> and <c>vector(n)</c> columns take, at compatibility levels 160 and 170, sent through the mssql
/// driver the emit-check package pins as a table-valued parameter's rows, each column declared as the generated function declares
/// it: text, which the server parses row by row as it parses a parameter of the type, and refuses with the parameter's error, then
/// 8061, before the procedure runs. Decision 0196 rests on these. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class TableTypeJsonObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [160, 170];

    private const string Rows = "CREATE TYPE dbo.obs_jr AS TABLE (id int NOT NULL, j json NULL, v vector(3) NULL);";

    private const string Required = "CREATE TYPE dbo.obs_jr_required AS TABLE (id int NOT NULL, j json NOT NULL, v vector(3) NOT NULL);";

    private const string Sink = "CREATE TABLE dbo.obs_jr_sink (n int NOT NULL);";

    private static readonly string[] Procedures =
    [
        "CREATE PROCEDURE dbo.obs_jr_read @rows dbo.obs_jr READONLY AS SELECT (SELECT id, CAST(j AS nvarchar(max)) AS j, CAST(v AS varchar(max)) AS v FROM @rows ORDER BY id FOR JSON PATH, INCLUDE_NULL_VALUES) AS v;",
        "CREATE PROCEDURE dbo.obs_jr_required_read @rows dbo.obs_jr_required READONLY AS SELECT (SELECT id FROM @rows FOR JSON PATH) AS v;",
        "CREATE PROCEDURE dbo.obs_jr_json @j json AS SELECT CAST(@j AS nvarchar(max)) AS v;",
        "CREATE PROCEDURE dbo.obs_jr_write @rows dbo.obs_jr READONLY AS BEGIN INSERT INTO dbo.obs_jr_sink VALUES (1); SELECT COUNT(*) AS v FROM @rows; END;",
    ];

    /// <summary>Runs <paramref name="calls"/> in a database of the test's own at compatibility <paramref name="level"/>, its types and procedures committed first.</summary>
    private async Task<(IReadOnlyList<MssqlDriver.Response> Responses, int Sunk)> AtLevel(int level, IReadOnlyList<MssqlDriver.Call> calls, bool transaction = false, string? module = null)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
        foreach (var batch in (string[])[Rows, Required, Sink, .. Procedures])
            await scratch.ExecuteAsync(batch, token);
        // Without a transaction unless asked: a refused table ends one (observed below), which would end every call after it.
        var responses = await MssqlDriver.RunAsync(server, module, [], calls, token, committed: scratch, transaction: transaction);
        await using var connection = await scratch.OpenAsync(token);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM dbo.obs_jr_sink;";
        return (responses, (int)await count.ExecuteScalarAsync(token));
    }

    /// <summary>A table of <c>dbo.obs_jr</c>'s rows, <c>j</c> and <c>v</c> declared as <paramref name="type"/> (<c>NVarChar(MAX)</c>, as the generated function declares them).</summary>
    private static MssqlDriver.TableValue Table(IReadOnlyList<IReadOnlyList<object?>> rows, string name = "obs_jr", string type = "NVarChar", object[]? args = null) =>
        new(new("dbo", name, [new("id", "Int"), new("j", type, args ?? ["MAX"]), new("v", type, args ?? ["MAX"])], rows));

    private static MssqlDriver.Call Send(string name, MssqlDriver.TableValue table, string procedure = "dbo.obs_jr_read") =>
        new(name, false, Procedure: procedure, Parameters: new Dictionary<string, object?> { ["rows"] = table });

    /// <summary>
    /// What the server made of a call: the first row's <c>v</c>, or the error: its numbers in order (the value's own, then 8061) for
    /// the server's, or the driver's code for one it raised itself.
    /// </summary>
    private static string Outcome(MssqlDriver.Response response) => response.Error is { } error
        ? error.Preceding.Count > 0 ? string.Join(" then ", error.Preceding.Select(n => n.ToString(CultureInfo.InvariantCulture)))
            : error.Number?.ToString(CultureInfo.InvariantCulture) ?? error.Code ?? error.Message
        : response.Recordsets[0].Rows[0].GetProperty("v") is { ValueKind: System.Text.Json.JsonValueKind.Null } ? "null"
        : response.Recordsets[0].Rows[0].GetProperty("v").ToString();

    private const char ByteOrderMark = (char)0xFEFF;

    /// <summary>Each text, with the error the server refuses it with in a <c>json</c> column, or null where it takes it.</summary>
    private static readonly (string Text, int? Refused)[] JsonTexts =
    [
        ("{\"a\":1}", null), ("[1,2]", null), ("{}", null), ("[]", null), (" {\"a\" : 1} ", null), ("\t[\n1\r\n]", null),
        ("{\"a\":1,\"a\":2}", null), ("{\"a\":\"\\ud800\"}", null), ("{\"s\":\"é中😀\"}", null), ("{\"k\":-0}", null),
        ("{\"k\":123456789012345678901234567890}", null), ("{\"k\":99999999999999999999999999999999999999}", null),
        ("{\"k\":1E2}", null), ("{\"k\":5e-324}", null), ("{\"k\":1e-400}", null),
        ("{\"s\":\"" + new string('x', 10_000) + "\"}", null),
        (new string('[', 128) + new string(']', 128), null),

        // A scalar at the top: the type holds an object or an array.
        ("1", 13609), (" 1 ", 13609), ("\"s\"", 13609), ("true", 13609), ("false", 13609), ("null", 13609),

        // Not JSON.
        ("", 13609), (" ", 13609), ("{", 13609), ("{a:1}", 13609), ("{'a':1}", 13609), ("[1,2,]", 13609), ("{\"a\":1} x", 13609),
        ("[NaN]", 13609), ("[01]", 13609), ("[.5]", 13609), ("[+1]", 13609), ("[0x10]", 13609), ("[1][2]", 13609),
        (ByteOrderMark + "{\"a\":1}", 13609), ("{\"a\":1}\0", 13609), ("{\"s\":\"a\u0001b\"}", 13609),

        // Nesting past 128 levels.
        (new string('[', 129) + new string(']', 129), 13645),

        // A number the type reads into numeric(38) and can't: an exponent's 1e37 and above, or 39 digits.
        ("{\"k\":1e37}", 1007), ("{\"k\":-9.9e37}", 1007), ("{\"k\":1e38}", 1007), ("{\"k\":3.4e38}", 1007),
        ("{\"k\":1.7976931348623157e308}", 1007), ("{\"k\":1e400}", 1007), ("{\"k\":100000000000000000000000000000000000000}", 1007),
    ];

    [Fact]
    public async Task A_json_column_takes_the_text_of_an_object_or_array_and_refuses_the_rest_with_a_json_parameter_s_error_then_8061()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [.. JsonTexts.SelectMany(t => new MssqlDriver.Call[]
            {
                Send(t.Text, Table([[1, t.Text, null]])),
                new(t.Text, false, Procedure: "dbo.obs_jr_json", Parameters: new Dictionary<string, object?> { ["j"] = new MssqlDriver.Typed("NVarChar", t.Text, ["MAX"]) }),
            })]);

            Assert.Equal(
                JsonTexts.Select(t => $"{level} {t.Text}: {(t.Refused is { } n ? $"{n} then 8061 | {n}" : "taken | taken")}"),
                responses.Chunk(2).Zip(JsonTexts, (r, t) =>
                    $"{level} {t.Text}: {(r[0].Error is null ? "taken" : Outcome(r[0]))} | {(r[1].Error is null ? "taken" : Outcome(r[1]))}"));
        }
    }

    [Fact]
    public async Task A_vector_column_refuses_each_row_as_a_vector_parameter_refuses_it_then_8061()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        const string Kept = "[3.4028235e+038,1.0000000e+000,1.0000000e+000]";
        (string Text, string Outcome)[] texts =
        [
            ("[1,2,3]", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"), (" [ 1 , 2 , 3 ] ", "[1.0000000e+000,2.0000000e+000,3.0000000e+000]"),
            ("[0.1,0.2,0.3]", "[1.0000000e-001,2.0000000e-001,3.0000001e-001]"), ("[5e-324,1e2,-0]", "[0.0000000e+000,1.0000000e+002,0.0000000e+000]"),
            ("[3.4028235677973362e+38,1,1]", Kept),
            ("[1,2]", "42204 then 8061"), ("[1,2,3,4]", "42204 then 8061"),
            ("[" + string.Join(',', Enumerable.Range(0, 1998)) + "]", "42204 then 8061"),
            ("[" + string.Join(',', Enumerable.Range(0, 1999)) + "]", "13671 then 8061"),
            ("[]", "13670 then 8061"), ("null", "13670 then 8061"), ("1", "13670 then 8061"), ("{\"a\":1}", "13670 then 8061"),
            ("[null,1,1]", "13670 then 8061"), ("[\"1\",2,3]", "13670 then 8061"), ("[[1],2,3]", "13670 then 8061"),
            ("", "13609 then 8061"), ("[NaN,1,1]", "13609 then 8061"), ("[1,2,3,]", "13609 then 8061"), ("[01,2,3]", "13609 then 8061"),
            ("[1e39,1,1]", "42241 then 8061"), ("[3.4028235677973366e+38,1,1]", "42241 then 8061"),
        ];

        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [.. texts.Select(t => Send(t.Text, Table([[1, null, t.Text]])))]);

            Assert.Equal(
                texts.Select(t => $"{level} {t.Text}: {t.Outcome}"),
                responses.Zip(texts, (r, t) => $"{level} {t.Text}: {(r.Error is null ? System.Text.Json.JsonDocument.Parse(Outcome(r)).RootElement[0].GetProperty("v").GetString() : Outcome(r))}"));
        }
    }

    [Fact]
    public async Task A_json_or_vector_column_takes_null_only_where_it_is_nullable_and_never_the_json_text_null()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level,
            [
                Send("nullable, NULL", Table([[1, null, null]])),
                Send("NOT NULL, given", Table([[1, "{}", "[1,2,3]"]], "obs_jr_required"), "dbo.obs_jr_required_read"),
                Send("NOT NULL json, NULL", Table([[1, null, "[1,2,3]"]], "obs_jr_required"), "dbo.obs_jr_required_read"),
                Send("NOT NULL vector, NULL", Table([[1, "{}", null]], "obs_jr_required"), "dbo.obs_jr_required_read"),
                Send("json, the text null", Table([[1, "null", null]])),
                Send("vector, the text null", Table([[1, null, "null"]])),
            ]);

            Assert.Equal(
                [
                    $"{level} nullable, NULL: [{{\"id\":1,\"j\":null,\"v\":null}}]",
                    $"{level} NOT NULL, given: [{{\"id\":1}}]",
                    $"{level} NOT NULL json, NULL: 515 then 8061",
                    $"{level} NOT NULL vector, NULL: 515 then 8061",
                    $"{level} json, the text null: 13609 then 8061",
                    $"{level} vector, the text null: 13670 then 8061",
                ],
                responses.Select(r => $"{level} {r.Name}: {Outcome(r)}"));
        }
    }

    [Fact]
    public async Task Text_sent_as_varchar_loses_what_its_code_page_can_t_hold_without_an_error()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        // The database's code page (1252 here) holds ü, ï and €, not the emoji, which varchar's conversion makes "??" and the
        // json column takes as it is. Sent as nvarchar, as the generated function sends it, the text arrives whole.
        const string Text = "{\"a\":\"ünï€😀\"}";
        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [Send("varchar", Table([[1, Text, null]], type: "VarChar")), Send("nvarchar", Table([[1, Text, null]]))]);

            Assert.Equal(
                [$"{level} varchar: {{\"a\":\"ünï€??\"}}", $"{level} nvarchar: {Text}"],
                responses.Select(r => $"{level} {r.Name}: {System.Text.Json.JsonDocument.Parse(Outcome(r)).RootElement[0].GetProperty("j").GetString()}"));
        }
    }

    [Fact]
    public async Task A_json_or_vector_column_takes_text_of_a_string_type_long_enough_to_hold_it()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        // Each declared type with a good row for both columns, then a bad json and a bad vector; the generated function declares
        // nvarchar(max).
        (string Name, string Type, object[]? Args, string Taken, string Refused)[] declared =
        [
            ("nvarchar(max)", "NVarChar", ["MAX"], "taken", "13609 then 8061 | 42204 then 8061"),
            ("varchar(max)", "VarChar", ["MAX"], "taken", "13609 then 8061 | 42204 then 8061"),
            ("nvarchar(4000)", "NVarChar", [4000], "taken", "13609 then 8061 | 42204 then 8061"),
            ("nvarchar(7), the text's length", "NVarChar", [7], "taken", "13609 then 8061 | 42204 then 8061"),
            ("varchar(8000)", "VarChar", [8000], "taken", "13609 then 8061 | 42204 then 8061"),
            ("nchar(20)", "NChar", [20], "taken", "13609 then 8061 | 42204 then 8061"),
            ("ntext", "NText", [], "taken", "13609 then 8061 | 42204 then 8061"),
            ("xml", "Xml", [], "taken", "13609 then 8061 | 42204 then 8061"),
            ("nvarchar(5), shorter", "NVarChar", [5], "8037 then 8061", "13609 then 8061 | 42204 then 8061"),
            ("text", "Text", [], "206 then 8061", "206 then 8061 | 206 then 8061"),
            ("varbinary(max)", "VarBinary", ["MAX"], "EREQUEST", "EREQUEST | EREQUEST"),
            ("float", "Float", [], "EREQUEST", "EREQUEST | EREQUEST"),
        ];

        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [.. declared.SelectMany(d => new[]
            {
                Send(d.Name, Table([[1, "{\"a\":1}", "[1,2,3]"]], type: d.Type, args: d.Args)),
                Send(d.Name, Table([[1, "{a", null]], type: d.Type, args: d.Args)),
                Send(d.Name, Table([[1, null, "[1,2]"]], type: d.Type, args: d.Args)),
            })]);

            Assert.Equal(
                declared.Select(d => $"{level} {d.Name}: {d.Taken} / {d.Refused}"),
                responses.Chunk(3).Zip(declared, (r, d) =>
                    $"{level} {d.Name}: {(r[0].Error is null ? "taken" : Outcome(r[0]))} / {Outcome(r[1])} | {Outcome(r[2])}"));
        }
    }

    [Fact]
    public async Task A_javascript_array_in_a_vector_column_is_refused_by_the_driver_and_nothing_is_sent()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        // So the generated function sends the array's JSON text, which its schema makes, never the array.
        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [Send("array", Table([[1, null, OneTwoThree]]))]);

            var error = Assert.Single(responses).Error!;
            Assert.Equal(("EREQUEST", null), (error.Code, error.Number));
            Assert.Empty(error.Preceding);
        }
    }

    [Fact]
    public async Task One_refused_row_fails_the_whole_call_before_the_procedure_s_body_runs()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, sunk) = await AtLevel(level,
            [
                Send("good, good", Table([[1, "{}", "[1,2,3]"], [2, "[]", "[4,5,6]"]]), "dbo.obs_jr_write"),
                Send("good, bad json", Table([[1, "{}", "[1,2,3]"], [2, "{", "[4,5,6]"]]), "dbo.obs_jr_write"),
                Send("bad json, good", Table([[1, "{", "[1,2,3]"], [2, "[]", "[4,5,6]"]]), "dbo.obs_jr_write"),
                Send("good, bad vector", Table([[1, "{}", "[1,2,3]"], [2, "[]", "[4,5]"]]), "dbo.obs_jr_write"),
                Send("no rows", Table([]), "dbo.obs_jr_write"),
            ]);

            Assert.Equal(
                [$"{level} good, good: 2", $"{level} good, bad json: 13609 then 8061", $"{level} bad json, good: 13609 then 8061", $"{level} good, bad vector: 42204 then 8061", $"{level} no rows: 0"],
                responses.Select(r => $"{level} {r.Name}: {Outcome(r)}"));

            // The body's insert ran for the two calls the server took, and for none it refused.
            Assert.Equal(2, sunk);
        }
    }

    /// <summary>A call and what the session holds after it, each in a transaction the caller began and wrote in.</summary>
    private static readonly (string Name, object? Id, string? J, string? V, string Outcome)[] InTransaction =
    [
        ("good", 1, "{}", "[1,2,3]", "taken: trancount 1, kept 1"),
        ("bad json", 1, "{", null, "13609 then 8061 then 3621: trancount 0, kept 0"),
        ("bad vector", 1, null, "[1,2]", "42204 then 8061 then 3621: trancount 0, kept 0"),
        ("vector past real", 1, null, "[1e39,1,1]", "42241 then 8061 then 3621: trancount 0, kept 0"),
        ("NULL in the NOT NULL int", null, null, null, "515 then 8061 then 3621: trancount 0, kept 0"),
    ];

    private static readonly int[] OneTwoThree = [1, 2, 3];

    [Fact]
    public async Task A_refused_table_valued_parameter_ends_the_caller_s_transaction_whatever_its_column_refused()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        // Through SqlClient, which says what the session holds after the call. An int column's NULL (515) is the control: any
        // refused row ends the transaction, not only JSON text.
        foreach (var level in server.Levels([.. Levels]))
            Assert.Equal(InTransaction.Select(c => $"{level} {c.Name}: {c.Outcome}"), await InTransactionAt(level));

        // Through the mssql driver, in a transaction: after the refused call, the next request on it fails, since the server ended it.
        var (responses, _) = await AtLevel(170,
        [
            new("write", false, Batch: "INSERT INTO dbo.obs_jr_sink VALUES (1);"),
            Send("bad json", Table([[1, "{", null]])),
            new("next", false, Batch: "SELECT 1 AS v;"),
        ], transaction: true);
        Assert.Equal(["taken", "13609 then 8061", "ENOTBEGUN"], responses.Select(r => r.Error is null ? "taken" : Outcome(r)));
    }

    /// <summary>Each of <see cref="InTransaction"/>'s calls on one connection at compatibility <paramref name="level"/>, and what the session held after it.</summary>
    private async Task<List<string>> InTransactionAt(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
        foreach (var batch in (string[])[Rows, Sink, Procedures[0]])
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);

        var outcomes = new List<string>();
        foreach (var call in InTransaction)
        {
            await Execute(connection, "BEGIN TRANSACTION; INSERT INTO dbo.obs_jr_sink VALUES (1);", token);
            var sent = await SendRow(connection, call.Id, call.J, call.V, token);
            await using var state = connection.CreateCommand();
            state.CommandText = "SELECT @@TRANCOUNT, (SELECT COUNT(*) FROM dbo.obs_jr_sink);";
            await using (var reader = await state.ExecuteReaderAsync(token))
            {
                await reader.ReadAsync(token);
                outcomes.Add($"{level} {call.Name}: {sent}: trancount {reader.GetInt32(0)}, kept {reader.GetInt32(1)}");
            }

            await Execute(connection, "IF @@TRANCOUNT > 0 ROLLBACK; DELETE FROM dbo.obs_jr_sink;", token);
        }

        return outcomes;
    }

    /// <summary>Sends one row of <c>dbo.obs_jr</c> through SqlClient: "taken", or the errors' numbers in order.</summary>
    private static async Task<string> SendRow(DbConnection connection, object? id, string? j, string? v, CancellationToken token)
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(int));
        table.Columns.Add("j", typeof(string));
        table.Columns.Add("v", typeof(string));
        table.Rows.Add(id ?? DBNull.Value, (object?)j ?? DBNull.Value, (object?)v ?? DBNull.Value);
        await using var command = connection.CreateCommand();
        command.CommandText = "dbo.obs_jr_read";
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add(new SqlParameter("@rows", SqlDbType.Structured) { TypeName = "dbo.obs_jr", Value = table });
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return "taken";
        }
        catch (SqlException e)
        {
            return string.Join(" then ", e.Errors.Cast<SqlError>().Select(error => error.Number.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private static async Task Execute(DbConnection connection, string batch, CancellationToken token)
    {
#pragma warning disable CA2100 // The test's own batches.
        await using var command = connection.CreateCommand();
        command.CommandText = batch;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(token);
    }

    [Fact]
    public async Task No_alias_of_json_is_made_and_a_json_or_vector_column_can_t_be_a_key_or_of_float16()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        (string Name, string Batch, string Outcome)[] definitions =
        [
            ("alias of json", "CREATE TYPE dbo.obs_jr_alias FROM json;", "13657"),
            ("vector of float16", "CREATE TYPE dbo.obs_jr_half AS TABLE (v vector(3, float16) NULL);", "195"),
            ("json key", "CREATE TYPE dbo.obs_jr_json_key AS TABLE (j json NOT NULL PRIMARY KEY);", "1750"),
            ("vector key", "CREATE TYPE dbo.obs_jr_vector_key AS TABLE (v vector(3) NOT NULL UNIQUE);", "1750"),
            ("vector(1998)", "CREATE TYPE dbo.obs_jr_most AS TABLE (v vector(1998) NULL);", "made"),
            ("vector(1999)", "CREATE TYPE dbo.obs_jr_more AS TABLE (v vector(1999) NULL);", "2717"),
            ("vector(0)", "CREATE TYPE dbo.obs_jr_none AS TABLE (v vector(0) NULL);", "1001"),
            ("vector of float64", "CREATE TYPE dbo.obs_jr_double AS TABLE (v vector(3, float64) NULL);", "195"),
            ("vector of float32", "CREATE TYPE dbo.obs_jr_single AS TABLE (v vector(3, float32) NULL);", "made"),
            ("json check", "CREATE TYPE dbo.obs_jr_check AS TABLE (j json NULL CHECK (JSON_VALUE(j, '$.a') IS NOT NULL));", "made"),
            ("json default", "CREATE TYPE dbo.obs_jr_default AS TABLE (j json NOT NULL DEFAULT '{}');", "made"),
        ];

        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [.. definitions.Select(d => new MssqlDriver.Call(d.Name, false, Batch: d.Batch))]);

            Assert.Equal(
                definitions.Select(d => $"{level} {d.Name}: {d.Outcome}"),
                responses.Select(r => $"{level} {r.Name}: {(r.Error is null ? "made" : r.Error.Number?.ToString(CultureInfo.InvariantCulture))}"));
        }
    }

    [Fact]
    public async Task The_row_schema_s_verdict_on_a_vector_column_is_the_server_s()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        // The generated row schema checks a vector column's array and sends JSON.stringify's text, declared nvarchar(max), whatever
        // the schema said: the schema accepts a row exactly when the server takes it. A json column is held at "{}": its text's
        // check is held to the server in JsonTextObservationTests.
        var document = InferProcedure.Infer("dbo.*", [("rows.sql", Rows), ("required.sql", Required), .. Procedures.Take(2).Select((p, i) => ($"p{i}.sql", p))]);
        var module = ZodEmitter.Emit(document).Expected();

        const double Kept = 340282356779733623858607532500980858880d;
        const double Next = 340282356779733661637539395458142568448d;
        var values = new List<(string Name, object?[]? Value)>
        {
            ("three", [1d, 2d, 3d]), ("two", [1d, 2d]), ("four", [1d, 2d, 3d, 4d]), ("none", []), ("null", null),
            ("NaN", [new MssqlDriver.JsValue("NaN"), 1d, 1d]), ("Infinity", [new MssqlDriver.JsValue("Infinity"), 1d, 1d]),
            ("-0", [new MssqlDriver.JsValue("-0"), 0d, 0d]), ("null item", [null, 1d, 1d]), ("string item", ["1", 2d, 3d]),
            ("boolean item", [true, 2d, 3d]), ("greatest", [Kept, -Kept, 0d]), ("next", [Next, 0d, 0d]), ("-next", [-Next, 0d, 0d]),
            ("double's largest", [double.MaxValue, 0d, 0d]), ("below real", [double.Epsilon, 7.006492321624085e-46, 0d]),
            ("exponents", [1e21, 1e-7, -1.5e-300]),
        };

        // Seeded, so a failure is the same every run: across real's whole range of exponents, and close to each edge of it.
#pragma warning disable CA5394 // A seeded Random gives the same sample on every run, which is the point; nothing here is secret.
        var random = new Random(196);
        for (var i = 0; i < 200; i++)
        {
            var x = (i % 3) switch
            {
                0 => ((random.NextDouble() * 2) - 1) * Math.Pow(10, random.Next(-50, 40)),
                1 => Kept * (1 + ((random.NextDouble() - 0.5) * 2e-7)) * (random.Next(2) == 0 ? 1 : -1),
                _ => BitConverter.Int64BitsToDouble(random.NextInt64(0, 0x7FF0000000000000)) * (random.Next(2) == 0 ? 1 : -1),
            };
            values.Add(($"random {i}", [x, 0d, 0d]));
        }
#pragma warning restore CA5394

        static MssqlDriver.Call Call(string type, (string Name, object?[]? Value) v) => new(
            $"{type} {v.Name}",
            false,
            Procedure: type == "nullable" ? "dbo.obs_jr_read" : "dbo.obs_jr_required_read",
            Parameters: new Dictionary<string, object?>
            {
                ["rows"] = Table([[1, "{}", v.Value is null ? null : new MssqlDriver.StringifiedValue(v.Value)]], type == "nullable" ? "obs_jr" : "obs_jr_required"),
            },
            Accepts: type == "nullable" ? "ObsJrReadParamsSchema" : "ObsJrRequiredReadParamsSchema");

        foreach (var level in server.Levels([.. Levels]))
        {
            var (responses, _) = await AtLevel(level, [.. values.SelectMany(v => new[] { Call("nullable", v), Call("required", v) })], module: module);

            Assert.Equal(
                responses.Select(r => $"{level} {r.Name}: {(r.Error is null ? "taken" : "refused")}"),
                responses.Select(r => $"{level} {r.Name}: {(r.Accepted == true ? "taken" : "refused")}"));
            Assert.Equal(
                ["nullable three", "required three", "nullable null", "nullable -0", "required -0", "nullable greatest", "required greatest", "nullable below real", "required below real", "nullable exponents", "required exponents"],
                responses.Where(r => r.Error is null && !r.Name.Contains("random", StringComparison.Ordinal)).Select(r => r.Name));
        }
    }
}
