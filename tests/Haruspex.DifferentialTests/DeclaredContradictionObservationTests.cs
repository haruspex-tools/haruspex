using System.Text;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Each value a HAR2107 warning names, sent as the warning writes it to the procedure of <c>tests/fixtures/waybills</c> it is
/// given for, fails the call, under default options and again with <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off; and the
/// remedy the warning gives in the SQL lets the same value through
/// (docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md). The remedies in the declaration are applied in
/// <c>DeclaredContradictionTests</c>. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class DeclaredContradictionObservationTests(SqlServerFixture server)
{
    private static string Folder => Path.Combine(RepositoryPaths.Fixtures, "waybills");

    /// <summary>
    /// Each warning the fixture gives: the procedure, its parameter, the value named, the error the call fails with, and the
    /// procedure's text with the warning's remedy in the SQL applied, with the procedure whose text it replaces; none where the
    /// warning's only remedy is in the declaration.
    /// </summary>
    private static readonly (string Procedure, string Parameter, string Witness, int Error, string? Remedied, string? Remedy)[] Warnings =
    [
        ("book_slot", "@slot", """{"day":"x"}""", 241,
            "book_slot", "CREATE PROCEDURE ship.book_slot @slot nvarchar(max) AS SELECT TRY_CONVERT(date, day) AS day FROM OPENJSON(@slot) WITH (day nvarchar(4000) '$.day');"),
        ("count_boxes", "@load", """{"boxes":"xxx"}""", 245,
            "count_boxes", "CREATE PROCEDURE ship.count_boxes @load nvarchar(max) AS SELECT TRY_CONVERT(int, boxes) AS boxes FROM OPENJSON(@load) WITH (boxes nvarchar(4000) '$.boxes');"),
        ("dispatch", "@order", "[{}]", 13608,
            "load_lines", "CREATE PROCEDURE ship.load_lines @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku');"),
        ("find_parcel", "@query", """{"id":1}""", 8169,
            "find_parcel", "CREATE PROCEDURE ship.find_parcel @query nvarchar(max) AS SELECT TRY_CONVERT(uniqueidentifier, id) AS id FROM OPENJSON(@query) WITH (id nvarchar(4000) '$.id');"),
        ("first_depot", "@depots", "[]", 13608,
            "first_depot", "CREATE PROCEDURE ship.first_depot @depots nvarchar(max) AS DECLARE @depot nvarchar(20) = JSON_VALUE(@depots, '$.depot'); SELECT @depot AS depot;"),
        ("list_stops", "@trip", """{"stops":null}""", 13611,
            "list_stops", "CREATE PROCEDURE ship.list_stops @trip nvarchar(max) AS SELECT code FROM OPENJSON(@trip, '$.stops') WITH (code char(3) '$.code');"),
        ("place_lines", "@lines", "[{}]", 13608,
            "place_lines", "CREATE PROCEDURE ship.place_lines @lines nvarchar(max) AS SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', qty int '$.qty');"),
        ("place_lines", "@lines", """[{"sku":"","qty":true}]""", 245,
            "place_lines", "CREATE PROCEDURE ship.place_lines @lines nvarchar(max) AS SELECT sku, TRY_CONVERT(int, qty) AS qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty nvarchar(4000) '$.qty');"),
        ("price_parcel", "@quote", """{"price":true}""", 235,
            "price_parcel", "CREATE PROCEDURE ship.price_parcel @quote nvarchar(max) AS SELECT TRY_CONVERT(money, price) AS price FROM OPENJSON(@quote) WITH (price nvarchar(4000) '$.price');"),
        ("read_manifest", "@manifest", "\"x\"", 13609, null, null),
        ("register_parcel", "@parcel", """{"sender":"aa","recipient":"aa","service":"express","reference":"aaaaaaaaaaaaaaaa","insured":false,"weight":"x"}""", 8114,
            "register_parcel", "CREATE PROCEDURE ship.register_parcel @parcel nvarchar(max) AS SELECT TRY_CONVERT(decimal(9,3), weight) AS weight FROM OPENJSON(@parcel) WITH (weight nvarchar(4000) '$.weight');"),
        ("set_route", "@route", "{}", 13608,
            "set_route", "CREATE PROCEDURE ship.set_route @route nvarchar(max) AS DECLARE @depot nvarchar(20); SET @depot = JSON_VALUE(@route, '$.depot'); SELECT @depot AS depot;"),
        ("tag_parcel", "@labels", "{}", 13608,
            "tag_parcel", "CREATE PROCEDURE ship.tag_parcel @labels nvarchar(max) AS DECLARE @tags nvarchar(max) = JSON_QUERY(@labels, '$.tags'); SELECT @tags AS tags;"),
        ("tag_parcel", "@labels", """{"tags":true}""", 13624,
            "tag_parcel", "CREATE PROCEDURE ship.tag_parcel @labels nvarchar(max) AS DECLARE @tags nvarchar(max) = JSON_QUERY(@labels, '$.tags'); SELECT @tags AS tags;"),
        ("weigh", "@parcel", """{"weight":1e-7}""", 8114,
            "weigh", "CREATE PROCEDURE ship.weigh @parcel nvarchar(max) AS SELECT TRY_CONVERT(decimal(9,3), weight) AS weight FROM OPENJSON(@parcel) WITH (weight nvarchar(4000) 'strict $.weight');"),
        ("weigh", "@parcel", """{"weight":{}}""", 13624,
            "weigh", "CREATE PROCEDURE ship.weigh @parcel nvarchar(max) AS SELECT weight FROM OPENJSON(@parcel) WITH (weight decimal(9,3) '$.weight');"),
    ];

    public static TheoryData<string, string, string, int> Refused()
    {
        var data = new TheoryData<string, string, string, int>();
        foreach (var w in Warnings)
            data.Add(w.Procedure, w.Parameter, w.Witness, w.Error);
        return data;
    }

    public static TheoryData<string, string, string, string, string> Remedied()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var w in Warnings.Where(w => w.Remedy is not null))
            data.Add(w.Procedure, w.Parameter, w.Witness, w.Remedied ?? "", w.Remedy ?? "");
        return data;
    }

    [GeneratedRegex("^ship\\.(?<procedure>\\w+)'s (?<parameter>@\\w+) is declared to allow (?<witness>.*?), which the procedure fails on: ")]
    private static partial Regex Warning();

    [Fact]
    public void Each_warning_the_fixture_gives_has_a_row_here_with_the_value_it_names()
    {
        var project = SqlProject.Load(Path.Combine(Folder, "database"));
        var read = ConfigReader.Read(File.ReadAllBytes(Path.Combine(Folder, "haruspex.json")), Path.Combine(Folder, "haruspex.json"), Folder);
        var run = project.Infer(project.Procedures, read.Expected());

        var found = run.Diagnostics
            .Where(d => d.Code.ToString() == "HAR2107")
            .Select(d => Warning().Match(d.Message))
            .Select(m => $"{m.Groups["procedure"].Value} {m.Groups["parameter"].Value} {m.Groups["witness"].Value}");
        Assert.Equal(Warnings.Select(w => $"{w.Procedure} {w.Parameter} {w.Witness}"), found);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Each_value_a_warning_names_fails_the_call_whatever_the_sessions_options(string procedure, string parameter, string witness, int error)
    {
        var call = $"EXEC ship.{procedure} {parameter} = N'{witness.Replace("'", "''", StringComparison.Ordinal)}';";
        Assert.Equal($" ! {error}", (await ObservedCall.Run(server, Setup(), "SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + call)).ToString());
        Assert.Equal($" ! {error}", (await ObservedCall.Run(server, Setup(), "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + call)).ToString());
    }

    [Theory]
    [MemberData(nameof(Remedied))]
    public async Task The_remedy_in_the_sql_lets_the_value_through_whatever_the_sessions_options(string procedure, string parameter, string witness, string remedied, string remedy)
    {
        var call = $"EXEC ship.{procedure} {parameter} = N'{witness.Replace("'", "''", StringComparison.Ordinal)}';";
        var setup = Setup(remedied, remedy);
        Assert.DoesNotContain("!", (await ObservedCall.Run(server, setup, "SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + call)).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("!", (await ObservedCall.Run(server, setup, "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + call)).ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A <c>varchar</c> parameter's code page turns a character past ASCII into another by best fit, so a value with a key
    /// <c>"skŭ"</c>, sent as written, reaches the read as <c>"sku"</c> and the call returns; sent as a JSON escape, it is kept and the
    /// strict read fails. A caller may send either, so such a value is never named at a <c>char</c> or <c>varchar</c> parameter.
    /// An <c>nvarchar</c> parameter keeps it either way.
    /// </summary>
    [Theory]
    [InlineData("varchar(max)", "[{\"skŭ\":\"\"}]", "sku: ")]
    [InlineData("varchar(max)", "[{\"sk\\u016d\":\"\"}]", " ! 13608")]
    [InlineData("nvarchar(max)", "[{\"skŭ\":\"\"}]", " ! 13608")]
    public async Task A_varchar_parameter_may_turn_a_key_past_ascii_into_one_the_read_takes(string type, string value, string outcome) =>
        Assert.Equal(outcome, (await ObservedCall.Run(
            server,
            [$"CREATE PROCEDURE dbo.hx_lines @p {type} AS SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');"],
            $"EXEC dbo.hx_lines @p = N'{value}';")).ToString());

    /// <summary>A value longer than the parameter is cut short, and fails as text that isn't JSON, not at the read.</summary>
    [Fact]
    public async Task A_value_longer_than_the_parameter_fails_as_text_that_is_not_json() =>
        Assert.Equal(" ! 13609", (await ObservedCall.Run(
            server,
            ["CREATE PROCEDURE dbo.hx_count @p nvarchar(12) AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');"],
            "EXEC dbo.hx_count @p = N'{\"c\":\"xxxxxxxxxxxxxxxxxxxx\"}';")).ToString());

    /// <summary>
    /// The range each remedy states: its ends convert, under default options and with <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off;
    /// a value past one end fails under default options (under them off, an overflow may be NULL instead, lost either way).
    /// </summary>
    [Theory]
    [InlineData("tinyint", "0", "255", "-1", 244)]
    [InlineData("int", "-2147483648", "2147483647", "2147483648", 248)]
    [InlineData("decimal(9,3)", "-999999.999", "999999.999", "1000000", 8115)]
    [InlineData("smallmoney", "-214748.3648", "214748.3647", "214748.3648", 8115)]
    [InlineData("date", "\"0001-01-01\"", "\"9999-12-31\"", "\"0000-01-01\"", 241)]
    [InlineData("real", "-3.4028235e38", "3.4028235e38", "1e39", 8115)]
    [InlineData("float", "-1.7976931348623157e308", "1.7976931348623157e308", "1e309", 8115)]
    [InlineData("time", "\"00:00:00-14:00\"", "\"23:59:59.999999999+14:00\"", "\"23:59:59+14:01\"", 241)]
    [InlineData("datetime2", "\"0001-01-01\"", "\"9999-12-31\"", "\"0000-01-01\"", 241)]
    [InlineData("datetimeoffset", "\"0001-01-01\"", "\"9999-12-31\"", "\"0000-01-01\"", 241)]
    [InlineData("datetime", "\"1753-01-01\"", "\"9999-12-31\"", "\"1752-12-31\"", 242)]
    [InlineData("smalldatetime", "\"1900-01-01\"", "\"2079-06-06\"", "\"2079-06-07\"", 242)]
    public async Task The_range_a_remedy_states_converts_and_one_past_it_fails(string type, string least, string greatest, string past, int error)
    {
        string Read(string value, bool off) =>
            $"{(off ? "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;" : "SET ANSI_WARNINGS ON; SET ARITHABORT ON;")} DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');";
        foreach (var off in new[] { false, true })
        {
            Assert.DoesNotContain("!", (await ObservedCall.Run(server, [], Read(least, off))).ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("!", (await ObservedCall.Run(server, [], Read(greatest, off))).ToString(), StringComparison.Ordinal);
        }

        Assert.Equal($" ! {error}", (await ObservedCall.Run(server, [], Read(past, false))).ToString());
    }

    /// <summary>
    /// What a <c>time</c> remedy names in words, as <c>"format": "time"</c> allows each: a lower-case <c>z</c>, a leap second and a
    /// tenth fractional digit fail the conversion, under default options and with <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off.
    /// </summary>
    [Theory]
    [InlineData("\"10:20:30z\"")]
    [InlineData("\"23:59:60Z\"")]
    [InlineData("\"10:20:30.1234567890Z\"")]
    public async Task A_time_column_refuses_forms_format_time_allows(string value)
    {
        var read = $"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a time '$.a');";
        Assert.Equal(" ! 241", (await ObservedCall.Run(server, [], "SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + read)).ToString());
        Assert.Equal(" ! 241", (await ObservedCall.Run(server, [], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + read)).ToString());
    }

    /// <summary>
    /// The fixture's schema and procedures, each batch alone, without its extended properties; with <paramref name="remedied"/>'s text
    /// replaced by <paramref name="remedy"/> when given.
    /// </summary>
    private static string[] Setup(string? remedied = null, string? remedy = null)
    {
        var batches = new List<string> { "CREATE SCHEMA ship;" };
        foreach (var file in Directory.GetFiles(Path.Combine(Folder, "database", "procedures"), "*.sql").Order(StringComparer.Ordinal))
        {
            if (Path.GetFileNameWithoutExtension(file) == remedied)
            {
                batches.Add(remedy ?? "");
                continue;
            }

            var text = File.ReadAllText(file, Encoding.UTF8);
            batches.AddRange(text.Split("\nGO\n", StringSplitOptions.TrimEntries).Where(b => !b.Contains("sp_addextendedproperty", StringComparison.Ordinal)));
        }

        return [.. batches];
    }
}
