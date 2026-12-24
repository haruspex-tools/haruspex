using System.Data.Common;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Mssql;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Every pair of the SQL types only their names tell apart in the IR, held to the server: one type is said to fit another exactly where none of
/// the values tried is refused or changed on the way. Each value goes from a variable of the one to a parameter of the other, comes back from an
/// <c>OUTPUT</c> parameter, or is written into JSON the application's own schema reads
/// (docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md).
/// </summary>
public class SqlTypeFitTests(SqlServerFixture server)
{
    /// <summary>Types that hold the same kind of value, each with values at its edges: those a type near it refuses, rounds or cuts.</summary>
    private static readonly (string Type, string[] Values)[][] Families =
    [
        [
            ("float", ["0.1", "1e300", "16777217", "1e-300", "2.5"]),
            ("real", ["0.1", "3.4e38", "16777216", "2.5"]),
        ],
        [
            ("varchar(max)", ["''", "'plain'", "'caf' + CHAR(233)", "REPLICATE(CONVERT(varchar(max), 'x'), 9000)"]),
            ("nvarchar(max)", ["N''", "N'plain'", "NCHAR(26085)", "NCHAR(365)", "REPLICATE(CONVERT(nvarchar(max), N'x'), 9000)"]),
        ],
        [
            ("time(0)", ["'23:59:59'", "'00:00:00'"]),
            ("time(3)", ["'23:59:59.999'", "'01:02:03.004'"]),
            ("time(7)", ["'23:59:59.9999999'", "'01:02:03.0000004'"]),
        ],
        [
            ("smalldatetime", ["'1900-01-01'", "'2079-06-06T23:59:00'", "'2026-11-16T08:31:00'"]),
            ("datetime", ["'1753-01-01'", "'9999-12-31T23:59:59.997'", "'2026-11-16T08:30:00.003'", "'2026-11-16T08:30:00.007'"]),
            ("datetime2(0)", ["'0001-01-01'", "'9999-12-31T23:59:59'", "'2026-11-16T08:30:01'"]),
            ("datetime2(2)", ["'0001-01-01'", "'2026-11-16T08:30:00.12'"]),
            ("datetime2(3)", ["'0001-01-01'", "'2026-11-16T08:30:00.124'", "'2026-11-16T08:30:00.999'"]),
            ("datetime2(7)", ["'0001-01-01'", "'2026-11-16T08:30:00.1234567'"]),
        ],
        [
            ("datetimeoffset(0)", ["'2026-11-16T08:30:01+05:30'"]),
            ("datetimeoffset(3)", ["'2026-11-16T08:30:00.124+05:30'"]),
            ("datetimeoffset(7)", ["'2026-11-16T08:30:00.1234567+05:30'"]),
        ],
        [
            ("varbinary(max)", ["0x", "0x00FF10"]),
            ("image", ["0x", "0x00FF10"]),
        ],
    ];

    private static IEnumerable<((string Type, string[] Values) From, (string Type, string[] Values) To)> Pairs =>
        Families.SelectMany(f => f.SelectMany(from => f.Where(to => to.Type != from.Type).Select(to => (from, to))));

    [Fact]
    public async Task A_parameter_fits_exactly_where_no_value_sent_is_refused_or_changed()
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        var wrong = new List<string>();
        foreach (var (sent, taken) in Pairs)
        {
            await RunAsync(connection, $"CREATE OR ALTER PROCEDURE dbo.keep @v {taken.Type}, @kept varbinary(max) OUTPUT AS BEGIN DECLARE @back {Variable(sent.Type)} = {Read("@v", taken.Type)}; SET @kept = {Bytes("@back", sent.Type)}; END");
            var lost = await LostAsync(connection, sent.Values, value =>
                $"DECLARE @v {Variable(sent.Type)} = {value}, @kept varbinary(max); EXEC dbo.keep @v = @v, @kept = @kept OUTPUT; SELECT CASE WHEN @kept = {Bytes("@v", sent.Type)} THEN 1 ELSE 0 END;");
            Compare(wrong, $"{sent.Type} sent to {taken.Type}", Fits(sent.Type, taken.Type, "@v {0}"), lost);
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task An_output_parameter_fits_exactly_where_no_value_comes_back_refused_or_changed()
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        var wrong = new List<string>();

        // An image has no variable to declare one with.
        foreach (var (declared, returned) in Pairs.Where(p => p.From.Type != "image" && p.To.Type != "image"))
        {
            var fits = Fits(declared.Type, returned.Type, "@v {0} OUTPUT");

            // The value also goes the other way, and the finding may be of that: only a type that takes what is sent says something of what comes back.
            if (!fits && !Fits(declared.Type, returned.Type, "@v {0}"))
                continue;
            var lost = await LostAsync(connection, returned.Values, async value =>
            {
                await RunAsync(connection, $"CREATE OR ALTER PROCEDURE dbo.give @v {returned.Type} OUTPUT AS SET @v = {value};");
                return $"DECLARE @v {declared.Type}, @given {returned.Type} = {value}; EXEC dbo.give @v = @v OUTPUT; SELECT CASE WHEN {Text("@v", declared.Type)} = {Text("@given", returned.Type)} THEN 1 ELSE 0 END;";
            });
            Compare(wrong, $"{returned.Type} back to {declared.Type}", fits, lost);
        }

        Assert.Empty(wrong);
    }

    /// <summary>What a <c>datetime</c> gives a caller that declares a finer type: a third of a millisecond, which one that reads milliseconds cuts to .996.</summary>
    [Fact]
    public async Task A_datetime_s_thousandths_come_back_whole_into_three_places_and_as_a_third_into_more()
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        await RunAsync(connection, "CREATE PROCEDURE dbo.give @v datetime OUTPUT AS SET @v = '2026-11-16T08:30:00.997';");

        static string Into(string type) => $"DECLARE @v {type}; EXEC dbo.give @v = @v OUTPUT; SELECT CONVERT(varchar(30), @v, 126);";
        Assert.Equal("2026-11-16T08:30:00.997", await RunAsync(connection, Into("datetime2(3)")));
        Assert.Equal("2026-11-16T08:30:00.9967", await RunAsync(connection, Into("datetime2(4)")));
        Assert.Equal("2026-11-16T08:30:00.9966667", await RunAsync(connection, Into("datetime2(7)")));
    }

    /// <summary>What a key of a parameter's JSON becomes in a column of another type, which the fit refuses for a <c>real</c> and calls undecided otherwise.</summary>
    [Theory]
    [InlineData("float", "real", "{\"v\":0.1}", "1.0000000000000001e-001", "1.0000000149011612e-001")]
    [InlineData("int", "real", "{\"v\":16777217}", "16777217", "1.6777216000000000e+007")]
    [InlineData("int", "bit", "{\"v\":255}", "255", "1")]
    [InlineData("nvarchar(5)", "varchar(5)", "{\"v\":\"\u65e5\"}", "\u65e5", "?")]
    public async Task A_key_read_into_another_type_becomes_another_value(string was, string now, string json, string before, string after)
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);

        static string Read(string type, string json) =>
            $"SELECT CONVERT(nvarchar(40), v{(type is "float" or "real" ? ", 3" : "")}) FROM OPENJSON(N'{json}') WITH (v {type} '$.v');";
        Assert.Equal((before, after), (await RunAsync(connection, Read(was, json)), await RunAsync(connection, Read(now, json))));
    }

    /// <summary>
    /// Each date and time type a key of <c>FOR JSON</c> had and has, called through the functions written for the one against the procedures of the
    /// other: the schema takes every value tried exactly where the type fits.
    /// </summary>
    [Fact]
    public async Task A_date_written_in_json_is_taken_by_the_application_s_schema_exactly_where_its_type_fits()
    {
        var pairs = Pairs.Where(p => p.From.Type.Contains("time", StringComparison.Ordinal)).ToList();
        static string Procedure(int i, string type) => $"CREATE PROCEDURE drift.slot_{i.ToString(CultureInfo.InvariantCulture)}_at @v varchar(40) AS SELECT TRY_CAST(@v AS {type}) AS at FOR JSON PATH;";
        IrDocument Inferred(Func<int, string> type) =>
            InferProcedure.Infer("drift.*", [("schema.sql", "CREATE SCHEMA drift;"), .. pairs.Select((_, i) => ($"p{i}.sql", Procedure(i, type(i))))]);
        var (known, met) = (Inferred(i => pairs[i].From.Type), Inferred(i => pairs[i].To.Type));
        var calls = pairs.SelectMany((p, i) => p.To.Values.Select(v => (Pair: i, Call: new GeneratedFunctions.Call(
            $"{p.To.Type} read as {p.From.Type}: {v}",
            MssqlEmitter.FunctionName(known.Objects.Single(o => o.Id == $"drift.slot_{i.ToString(CultureInfo.InvariantCulture)}_at").Name),
            new Dictionary<string, object?> { ["v"] = v.Trim('\'') })))).ToList();

        var responses = await GeneratedFunctions.RunAsync(
            server, known, ["EXEC (N'CREATE SCHEMA drift');", .. pairs.Select((p, i) => Procedure(i, p.To.Type))], [.. calls.Select(c => c.Call)], TestContext.Current.CancellationToken);

        var refused = IrFit.Of(known, met, new IrFitOptions()).Select(f => f.Change.Object).ToHashSet(StringComparer.Ordinal);
        var wrong = new List<string>();
        for (var i = 0; i < pairs.Count; i++)
        {
            var lost = calls.Zip(responses).Where(c => c.First.Pair == i && c.Second.Error is not null).Select(c => $"{c.First.Call.Name}: {c.Second.Error!.Name}").ToList();
            Compare(wrong, $"{pairs[i].To.Type} read as {pairs[i].From.Type}", !refused.Contains($"drift.slot_{i.ToString(CultureInfo.InvariantCulture)}_at"), lost);
        }

        Assert.Empty(wrong);
    }

    private static void Compare(List<string> wrong, string pair, bool fits, List<string> lost)
    {
        if (fits != (lost.Count == 0))
            wrong.Add($"{pair}: the operation says it {(fits ? "fits" : "doesn't")}, and {(lost.Count == 0 ? "every value was kept" : string.Join("; ", lost))}");
    }

    private static bool Fits(string known, string met, string parameter)
    {
        IrDocument Taking(string type) => InferProcedure.Infer(
            "drift.*", ("schema.sql", "CREATE SCHEMA drift;"), ("p.sql", $"CREATE PROCEDURE drift.p {string.Format(CultureInfo.InvariantCulture, parameter, type)} AS SELECT 1 AS n;"));
        return IrFit.Of(Taking(known), Taking(met), new IrFitOptions()).Count == 0;
    }

    /// <summary>The type a variable stands for a parameter's with: <c>image</c> has none.</summary>
    private static string Variable(string type) => type == "image" ? "varbinary(max)" : type;

    private static string Read(string value, string type) => type == "image" ? $"CAST({value} AS varbinary(max))" : value;

    /// <summary>A value's own bytes, which say more than <c>=</c> does: that ignores trailing spaces and, by its collation, case.</summary>
    private static string Bytes(string value, string type) => type is "float" or "real" ? $"CAST(CONVERT(varchar(50), {value}, 3) AS varbinary(max))" : $"CAST({value} AS varbinary(max))";

    /// <summary>A value as text that is the same for the same value of two types: a fraction without the zeros that end it.</summary>
    private static string Text(string value, string type) => type switch
    {
        "float" or "real" => $"CONVERT(varchar(50), CAST({value} AS float), 3)",
        _ when type.Contains("char", StringComparison.Ordinal) => $"CAST(CAST({value} AS nvarchar(max)) AS varbinary(max))",
        _ when type.Contains("offset", StringComparison.Ordinal) => $"CONVERT(varchar(40), CAST({value} AS datetimeoffset(7)), 126)",
        _ when type.StartsWith("time", StringComparison.Ordinal) => $"CONVERT(varchar(40), CAST({value} AS time(7)), 126)",

        // Through text: a datetime converted to a finer type is a third of a millisecond, not the thousandths it is written with.
        _ when type.Contains("date", StringComparison.Ordinal) => $"CAST(CONVERT(varchar(40), {value}, 126) AS datetime2(7))",
        _ => value,
    };

    private static Task<List<string>> LostAsync(DbConnection connection, string[] values, Func<string, string> batch) =>
        LostAsync(connection, values, value => Task.FromResult(batch(value)));

    /// <summary>The values the server refuses or changes, each with how.</summary>
    private static async Task<List<string>> LostAsync(DbConnection connection, string[] values, Func<string, Task<string>> batch)
    {
        var lost = new List<string>();
        foreach (var value in values)
        {
            try
            {
                if (await RunAsync(connection, await batch(value)) != "1")
                    lost.Add($"{value} was changed");
            }
            catch (SqlException e)
            {
                lost.Add($"{value} failed with {e.Number}");
            }
        }

        return lost;
    }

    private static async Task<string?> RunAsync(DbConnection connection, string batch)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The batches are this class's own, over its own types and values.
        command.CommandText = batch;
#pragma warning restore CA2100
        return Convert.ToString(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture);
    }
}
