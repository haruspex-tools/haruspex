using System.Text.Json;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// Calls the test database through the mssql driver, in Node, as an application does: the script
/// <c>tests/emit-check/src/driver.mjs</c>, with the driver version the package pins. The rest of the differential tests read
/// results with SqlClient and convert them as the driver would; this is how they see what the driver itself hands over.
/// </summary>
internal static class MssqlDriver
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Runs the setup, then each call, in one transaction that is rolled back, holding the database alone meanwhile, and
    /// returns what the driver handed over for each call.
    /// </summary>
    /// <param name="module">A generated module, written beside the script, whose schemas the calls' checks name; or null.</param>
    /// <param name="committed">
    /// When given, the calls run in this database of the test's own, with what it already holds committed, as a table type a
    /// table-valued parameter is sent as must be (see <see cref="GeneratedFunctions.RunAsync"/>).
    /// </param>
    /// <param name="transaction">
    /// Whether the setup and calls run in one transaction, rolled back; only with <paramref name="committed"/> may they run without,
    /// each statement committed in that database, so that a call whose error dooms a transaction leaves the next calls to run.
    /// </param>
    /// <param name="useUtc">The pool's <c>useUTC</c> option, which says whether the driver reads and writes a date's fields in UTC or in the process's zone; null for the driver's own, UTC.</param>
    /// <param name="startZone">The time zone the process starts in, or null for the machine's: the driver reads some of its zone as it loads, before any call's own.</param>
    public static async Task<IReadOnlyList<Response>> RunAsync(
        SqlServerFixture server, string? module, IReadOnlyList<string> setup, IReadOnlyList<Call> calls, CancellationToken token, ScratchDatabase? committed = null, bool transaction = true, bool? useUtc = null, string? startZone = null)
    {
        if (!transaction && committed is null)
            throw new ArgumentException("Only a database of the test's own may run calls without a transaction.", nameof(transaction));
        await server.RequireAsync();
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the mssql driver was not run");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            if (module is not null)
                await File.WriteAllTextAsync(Path.Combine(folder, "module.zod.ts"), module, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(
                Path.Combine(folder, "driver.json"),
                JsonSerializer.Serialize(new { module = module is null ? null : "module.zod.ts", setup, calls, transaction, useUTC = useUtc }, Json),
                token).ConfigureAwait(false);

            if (committed is not null)
            {
                Run(committed.DriverConfig);
            }
            else
            {
                using var session = await server.DriverAsync(token).ConfigureAwait(false);
                Run(session.Config);
            }

            void Run(string config) => Assert.True(
                EmitCheckPackage.TryRun(
                    "node",
                    [Path.Combine("src", "driver.mjs"), folder],
                    RepositoryPaths.EmitCheck,
                    startZone is null ? new() { ["HARUSPEX_DRIVER_CONFIG"] = config } : new Dictionary<string, string> { ["HARUSPEX_DRIVER_CONFIG"] = config, ["TZ"] = startZone },
                    out var output,
                    out var why),
                $"The mssql driver script failed ({why}):\n{output}");

            var observed = await File.ReadAllTextAsync(Path.Combine(folder, "observed.json"), token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Observed>(observed, Json)!.Calls;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>One call: a batch, or a procedure with its arguments, with the driver's parseJSON on or off.</summary>
    /// <param name="Parameters">The arguments: each a value the driver chooses a type for, or a <see cref="Typed"/> one.</param>
    /// <param name="Check">Whether to read its result sets as an application would and parse them with a schema of the module.</param>
    /// <param name="TimeZone">The time zone the driver runs in for this call (its process's <c>TZ</c>), or null for the machine's.</param>
    /// <param name="Accepts">A schema of the module to parse the parameters' values with, as an object by name, or null.</param>
    public sealed record Call(
        string Name,
        bool ParseJson,
        string? Batch = null,
        string? Procedure = null,
        IReadOnlyDictionary<string, object?>? Parameters = null,
        Check? Check = null,
        string? TimeZone = null,
        string? Accepts = null);

    /// <summary>
    /// An argument sent with one of the driver's types, <c>sql[Type](...Args)</c>, as a generated function sends it: an argument
    /// <c>"MAX"</c> is <c>sql.MAX</c>. A value JSON can't hold is a <see cref="JsValue"/>.
    /// </summary>
    public sealed record Typed(string Type, object? Value, IReadOnlyList<object>? Args = null);

    /// <summary>
    /// An <c>OUTPUT</c> parameter, bound with <c>request.output</c> as the driver's type <c>sql[Type](...Args)</c> and no value; what
    /// it holds when the procedure ends is in <see cref="Response.Output"/>. The script reads it as <c>{ "output": … }</c>.
    /// </summary>
    public sealed record OutputValue(OutputType Output);

    /// <summary>The driver's type an <see cref="OutputValue"/> is bound as.</summary>
    public sealed record OutputType(string Type, IReadOnlyList<object>? Args = null);

    /// <summary>A table-valued parameter: the table type by its schema and name, its columns in order, and its rows' values.</summary>
    public sealed record Table(string Schema, string Name, IReadOnlyList<TableColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

    /// <summary>A column of a <see cref="Table"/>: its name and the driver's type it is declared as, <c>sql[Type](...Args)</c>.</summary>
    public sealed record TableColumn(string Name, string Type, IReadOnlyList<object>? Args = null);

    /// <summary>How a <see cref="Table"/> is written for the script: <c>{ "table": … }</c>.</summary>
    public sealed record TableValue(Table Table);

    /// <summary>
    /// A JavaScript number JSON can't hold, by name (<c>NaN</c>, <c>Infinity</c>, <c>-Infinity</c> or <c>-0</c>), which the scripts read
    /// as <c>{ "js": … }</c>.
    /// </summary>
    public sealed record JsValue(string Js);

    /// <summary>
    /// A clock time as a generated function sends an <c>OUTPUT</c> parameter's, a <c>Date</c> whose local fields are its UTC ones, from its ISO 8601
    /// text, which the scripts read as <c>{ "clockTime": … }</c>.
    /// </summary>
    public sealed record ClockTimeValue(string ClockTime);

    /// <summary>
    /// Text the script makes with <c>JSON.stringify</c> of <paramref name="Stringify"/> (its <see cref="JsValue"/>s read first, at any
    /// depth), as a generated function sends JSON it takes as a value; a call's <see cref="Call.Accepts"/> schema parses the value
    /// itself. The script reads it as <c>{ "stringify": … }</c>.
    /// </summary>
    public sealed record StringifiedValue(object? Stringify);

    /// <summary>
    /// A number sent as its text, <paramref name="AsText"/>, as a generated function sends a decimal of more than 15 digits; a call's
    /// <see cref="Call.Accepts"/> schema parses the number itself. The script reads it as <c>{ "number": …, "asText": … }</c>.
    /// </summary>
    public sealed record NumberAsText(double Number, string AsText);

    /// <summary>
    /// A number typed as a generated function sends it to a <c>decimal(p,s)</c>, or to a <c>money</c> (19 and 4) or <c>smallmoney</c>
    /// (10 and 4) that isn't <c>OUTPUT</c>: as text past 15 digits (<c>docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md</c>).
    /// </summary>
    public static Typed DecimalSent(double value, int precision, int scale) =>
        precision > 15 ? new("VarChar", new NumberAsText(value, ExactNumber.Plain(value)), [41]) : new("Decimal", value, [precision, scale]);

    /// <summary>A JavaScript <c>Float32Array</c> of these numbers, which the script reads as <c>{ "float32Array": … }</c>.</summary>
    public sealed record Float32ArrayValue(IReadOnlyList<double> Float32Array);

    /// <summary>A JavaScript <c>bigint</c>, from its decimal digits, which the script reads as <c>{ "bigInt": … }</c>.</summary>
    public sealed record BigIntValue(string BigInt);

    /// <summary>A Node <c>Buffer</c>, from its bytes in base64, which the scripts read as <c>{ "bytes": … }</c>.</summary>
    public sealed record BytesValue(string Bytes);

    /// <summary>A plain <c>Uint8Array</c>, not a <c>Buffer</c>, from its bytes in base64, which the driver's script reads as <c>{ "uint8Array": … }</c>.</summary>
    public sealed record Uint8ArrayValue(string Uint8Array);

    /// <summary>
    /// The schema a call's results are parsed with, each result set's encoding, <c>json</c> or <c>rowset</c>, and how the
    /// application reads a JSON result set: the body of a JavaScript function of <c>result</c>, an object whose
    /// <c>recordset</c> is that result set, or undefined when it did not arrive.
    /// </summary>
    public sealed record Check(string Schema, IReadOnlyList<string> Results, string ReadJson);

#pragma warning disable CA1812 // Made by the JSON reader, from what the script wrote, never by code.

    /// <summary>
    /// What the driver handed over for a call: its result sets, or the error it threw, the check's outcome, and whether the
    /// schema the call names accepted its parameters.
    /// </summary>
    public sealed record Response(string Name, IReadOnlyList<Recordset> Recordsets, Error? Error, CheckOutcome? Check, bool? Accepted = null)
    {
        /// <summary>The call's return value as the driver reports it (<c>returnValue</c>); null for an error, or a batch.</summary>
        public int? ReturnValue { get; init; }

        /// <summary>The <c>OUTPUT</c> parameters' values by name, as the driver hands them over (<c>output</c>); null for an error.</summary>
        public JsonElement? Output { get; init; }
    }

    /// <summary>One result set as the driver hands it over: its columns' names and its rows (an object, or what the driver parsed).</summary>
    public sealed record Recordset(IReadOnlyList<string> Columns, IReadOnlyList<JsonElement> Rows);

    /// <summary>
    /// An error the driver threw, with its code (<c>EJSON</c> for JSON it could not parse, <c>EPARAM</c> for a value its own
    /// check of a type refused, <c>EREQUEST</c> for the server's error) and, for the server's, its number.
    /// </summary>
    public sealed record Error(string? Code, int? Number, string Message, IReadOnlyList<int> Preceding);

    /// <summary>Whether the schema accepted what the application read, and its first issues when not.</summary>
    public sealed record CheckOutcome(bool Success, IReadOnlyList<string> Issues);

    private sealed record Observed(IReadOnlyList<Response> Calls);

#pragma warning restore CA1812
}
