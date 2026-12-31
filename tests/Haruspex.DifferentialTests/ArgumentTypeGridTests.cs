using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which types a module is refused for as each argument of the built-in functions is what haruspex warns of
/// (<see cref="ArgumentTypes"/>, docs/decisions/0235): every built-in type but the CLR ones, and the NULL literal, in every argument
/// of <see cref="ArgumentCalls"/>, and some of them in every two arguments of a call.
/// </summary>
public class ArgumentTypeGridTests(SqlServerFixture server)
{
    private const string Null = "NULL";
    private const string Collation = "Latin1_General_100_CI_AS";

    private static readonly string[] Types =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(10)", "varchar(max)", "nchar(5)", "nvarchar(10)", "nvarchar(max)",
        "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "binary(4)", "varbinary(10)", "varbinary(max)", "xml", "sql_variant", "json", "vector(3)", "text", "ntext", "image", "rowversion",
    ];

    /// <summary>One type or more for each error a call may give.</summary>
    private static readonly string[] Beside = ["int", "varchar(10)", "nvarchar(max)", "date", "datetime", "varbinary(10)", "rowversion", "xml", "vector(3)", "float", Null];

    /// <summary>Its columns but those that every call of <see cref="ArgumentCalls"/> can read on any version.</summary>
    private static readonly (string Name, string Type)[] Columns = [("j", "json"), ("vec", "vector(3)"), .. Types.Select((t, i) => ($"c{i.ToString(CultureInfo.InvariantCulture)}", t))];

    private static readonly string Table = $"CREATE TABLE dbo.g (id int NULL, dt date NULL, dt2 datetime2(3) NULL, dto datetimeoffset(3) NULL, nv nvarchar(10) NULL, j json NULL, vec vector(3) NULL, u uniqueidentifier NULL, txt text COLLATE {Collation} NULL, {string.Join(", ", Types.Select((t, i) => $"c{i} {t}{(t is "text" or "ntext" ? $" COLLATE {Collation}" : "")} NULL"))});";

    /// <summary>
    /// The functions no row is for: those of no argument, those whose argument is a name, those another check has (a conversion,
    /// values of one type), and <c>GROUPING</c>, <c>NTILE</c> and the rest, whose argument's errors are left out.
    /// </summary>
    private static readonly string[] WithoutARow =
    [
        "getdate", "getutcdate", "sysdatetime", "sysutcdatetime", "sysdatetimeoffset", "current_timestamp", "pi", "newid", "rowcount_big", "xact_state", "scope_identity", "error_message", "error_number", "error_severity", "error_state", "error_line",
        "error_procedure", "min_active_rowversion", "host_id", "current_request_id", "app_name", "host_name", "current_transaction_id", "publishingservername", "get_filestream_transaction_context", "current_user", "session_user", "system_user", "user",
        "original_login", "context_info", "newsequentialid", "columns_updated", "eventdata", "original_db_name", "current_date", "current_timezone", "current_timezone_id", "row_number", "rank", "dense_rank", "cume_dist", "percent_rank",
        "next value for", "$partition", "identity", "update", "ai_generate_embeddings",
        "cast", "try_cast", "isnull", "coalesce", "nullif", "iif",
        "grouping", "grouping_id", "ntile",
    ];

    /// <summary>What haruspex warns of in each call with one argument varied, which is the same at each level.</summary>
    private static readonly Lazy<(List<Form> Forms, List<string?> Warned)> Single = new(() =>
    {
        List<Form> forms = [.. ArgumentCalls.All.SelectMany(Varied)];
        return (forms, Said(forms));
    });

    /// <summary>
    /// What the server refuses as one argument and haruspex doesn't say, since beside another argument of some type the server takes it
    /// or gives another error, since it takes it in another collation, or since what is written there may be a constant or sorted by: each function, its number of arguments, the
    /// argument varied, and the types.
    /// </summary>
    private static readonly string[] Unsaid =
    [
        "scalar.charindex of 2, argument 1: binary(4), varbinary(10), varbinary(max)",
        "scalar.charindex of 3, argument 1: binary(4), varbinary(10), varbinary(max)",
        "scalar.date_bucket of 4, argument 2: time(3), datetime, smalldatetime, datetime2(3), datetimeoffset(3)",
        "scalar.edit_distance of 2, argument 1: nchar(5), nvarchar(10)",
        "scalar.edit_distance of 3, argument 1: nchar(5), nvarchar(10)",
        "scalar.edit_distance_similarity of 2, argument 1: nchar(5), nvarchar(10)",
        "scalar.greatest, any argument: date, time(3), datetime2(3), datetimeoffset(3), uniqueidentifier",
        "scalar.jaro_winkler_distance of 2, argument 1: nchar(5), nvarchar(10)",
        "scalar.jaro_winkler_similarity of 2, argument 1: nchar(5), nvarchar(10)",
        "scalar.json_modify of 3, argument 3: json",
        "scalar.least, any argument: date, time(3), datetime2(3), datetimeoffset(3), uniqueidentifier",
        "scalar.textptr of 1, argument 1: NULL",
        "scalar.unistr of 1, argument 1: char(5), varchar(10), varchar(max)",
        "scalar.unistr of 2, argument 1: char(5), varchar(10), varchar(max)",
        "window.lag of 3, argument 1: date, time(3), datetime2(3), datetimeoffset(3), uniqueidentifier, xml, json, text, ntext, image",
        "window.lag of 3, argument 3: date, time(3), datetime, smalldatetime, datetime2(3), datetimeoffset(3), uniqueidentifier, xml, sql_variant, json, text, ntext, image",
        "window.lead of 3, argument 1: date, time(3), datetime2(3), datetimeoffset(3), uniqueidentifier, xml, json, text, ntext, image",
        "window.lead of 3, argument 3: date, time(3), datetime, smalldatetime, datetime2(3), datetimeoffset(3), uniqueidentifier, xml, sql_variant, json, text, ntext, image",
        "window.percentile_cont of 2, argument 1: date, time(3), datetime, smalldatetime, datetime2(3), datetimeoffset(3), uniqueidentifier, binary(4), varbinary(10), varbinary(max), xml, sql_variant, json, vector(3), text, ntext, image, rowversion",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_type_is_taken_or_refused_as_each_argument_as_haruspex_says(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(server.WithTypesItHas(Table), token);
        await using var session = await scratch.SessionAsync(token);

        // A call the level refuses whatever it is given, as TRIM's BOTH below 160 and REGEXP_LIKE below 170, is refused for that.
        var plain = await RefusedModules.EachStatement(session, [.. ArgumentCalls.All.Select(c => Select(string.Concat(c.Parts)))], token);
        var lacking = ArgumentCalls.All.Where((_, i) => plain[i] is not null).Select(c => c.Text).ToHashSet(StringComparer.Ordinal);
        Assert.True(level < 160 || lacking.All(c => (level == 160 && c.StartsWith("REGEXP_LIKE", StringComparison.Ordinal)) || !server.CanRead(c, Columns)), string.Join("\n", lacking));

        var (kept, errors) = await Compared(session, lacking, string.Create(CultureInfo.InvariantCulture, $"level {level}"), token);
        var (forms, warned) = Single.Value;
        var unsaid = kept.Zip(errors).Where(e => warned[e.First] is null && e.Second is not null).Select(e => forms[e.First])
            .GroupBy(f => Place(f.Call, f.Argument)).Select(g => $"{g.Key}: {string.Join(", ", Types.Append(Null).Intersect(g.Select(f => f.Type)))}").Order(StringComparer.Ordinal);
        var places = kept.Select(i => Place(forms[i].Call, forms[i].Argument)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(string.Join("\n", Unsaid.Select(OfTypesItHas).Where(u => u.Length > 0).Where(u => places.Contains(u[..u.IndexOf(':', StringComparison.Ordinal)])).Order(StringComparer.Ordinal)), string.Join("\n", unsaid));
        Assert.InRange(errors.Count(e => e is null), server.Has(ServerFeature.JsonType) ? 24738 : 23537, kept.Count - 1);
    }

    /// <summary>
    /// The database's collation, which the columns have, makes no warning wrong. A string of a collation with supplementary characters
    /// doesn't convert to <c>text</c> or <c>ntext</c> (4189), whatever the style, so those calls are left out there.
    /// </summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8")]
    [InlineData("Latin1_General_100_BIN2_UTF8")]
    [InlineData("Japanese_XJIS_140_CI_AS_VSS")]
    [InlineData("SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("Latin1_General_BIN2")]
    public async Task What_haruspex_warns_of_is_refused_in_each_collation(string collation)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await scratch.ExecuteAsync(server.WithTypesItHas(Table), token);
        await using var session = await scratch.SessionAsync(token);
        var plain = await RefusedModules.EachStatement(session, [.. ArgumentCalls.All.Select(c => Select(string.Concat(c.Parts)))], token);
        Assert.All(plain.Zip(ArgumentCalls.All), p => Assert.True(p.First is null or "4189" || !server.CanRead(p.Second.Text, Columns), p.First));
        await Compared(session, ArgumentCalls.All.Where((_, i) => plain[i] is not null).Select(c => c.Text).ToHashSet(StringComparer.Ordinal), collation, token);
    }

    [Fact]
    public async Task With_two_arguments_varied_the_error_haruspex_says_is_the_server_s_first()
    {
        var token = TestContext.Current.CancellationToken;
        await server.RequireAsync();
        List<Form> forms = [.. ArgumentCalls.All.Where(c => c.Count <= 4).SelectMany(Paired).Where(f => server.CanRead(f.Written, Columns))];
        var warned = Said(forms);
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(server.WithTypesItHas(Table), token);
        await using var session = await scratch.SessionAsync(token);
        var errors = await RefusedModules.EachStatement(session, [.. forms.Select(f => Select(f.Written))], token);

        // What only two arguments together are refused for is a known gap, so nothing said is no difference.
        var differences = Enumerable.Range(0, forms.Count).Where(i => warned[i] is not null && !Agrees(warned[i], errors[i]))
            .Select(i => $"{forms[i].Written}: haruspex {warned[i]}, SQL Server {errors[i] ?? "takes it"}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {forms.Count} differ:\n" + string.Join("\n", differences.Take(100)));
        Assert.InRange(warned.Count(w => w is not null), 1, forms.Count - 1);
    }

    /// <summary>
    /// What a function or an operator gives may be of a wider type than what it is given: <c>ABS</c> of a <c>tinyint</c> is an <c>int</c>, and <c>UPPER</c>
    /// of a <c>char</c> a <c>varchar</c>. Each is put where the table tells one from the other.
    /// </summary>
    [Fact]
    public async Task What_a_function_or_an_operator_gives_is_refused_as_an_argument_only_where_the_server_refuses_it()
    {
        string[] given =
        [
            "ABS({0})", "CEILING({0})", "FLOOR({0})", "ROUND({0}, 0)", "SUM({0})", "AVG({0})", "SUM(DISTINCT {0})", "AVG(DISTINCT {0})", "SUM({0}) OVER ()", "AVG({0}) OVER ()", "MIN({0})", "MAX({0})", "MIN({0}) OVER ()", "LAG({0}) OVER (ORDER BY id)", "FIRST_VALUE({0}) OVER (ORDER BY id)",
            "UPPER({0})", "LOWER({0})", "LTRIM({0})", "RTRIM({0})", "REVERSE({0})", "SUBSTRING({0}, 1, 2)", "LEFT({0}, 2)", "RIGHT({0}, 2)",
            "-{0}", "+{0}", "~{0}", "-(-{0})", "{0} + {0}", "{0} - {0}", "{0} * {0}", "{0} / {0}", "{0} % {0}", "{0} & {0}", "ISNULL({0}, {0})", "COALESCE({0}, {0})", "NULLIF({0}, {0})", "IIF(id = 1, {0}, {0})", "CASE WHEN id = 1 THEN {0} END", "(SELECT TOP 1 {0} FROM dbo.g)",
        ];
        string[] calls =
        [
            "CERTENCODED({0})", "BASE64_ENCODE(0x01, {0})", "CRYPT_GEN_RANDOM({0})", "REGEXP_COUNT('abc', 'a', {0})", "OBJECT_ID_FROM_NODE_ID({0})", "SESSION_CONTEXT({0})", "ABS({0})", "SQRT({0})", "LEN({0})", "REPLICATE('a', {0})", "CHOOSE({0}, 1, 2)", "BIT_COUNT({0})",
        ];
        await server.RequireAsync();
        List<string> statements = [.. from call in calls from value in given from type in Types select $"SELECT {string.Format(CultureInfo.InvariantCulture, call, string.Format(CultureInfo.InvariantCulture, value, Column(type)))} AS z FROM dbo.g;"];
        statements.RemoveAll(s => !server.CanRead(s, Columns));
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(server.WithTypesItHas(Table), token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(Table, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170);
        var said = Enumerable.Range(0, statements.Count).Select(i => warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"))).ToList();
        var differences = Enumerable.Range(0, statements.Count).Where(i => said[i] is not null && !Agrees(said[i], errors[i])).Select(i => $"{statements[i]} haruspex {said[i]}, SQL Server {errors[i] ?? "takes it"}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {statements.Count} differ:\n" + string.Join("\n", differences.Take(100)));
        Assert.InRange(said.Count(s => s is not null), statements.Count / 4, statements.Count - 1);
        Assert.Contains(errors, e => e is null);
    }

    /// <summary>
    /// JSON, its text and a column of each type haruspex doesn't model, through everything that takes a value (<see cref="OpaqueSweep"/>): a module
    /// is warned of only where the server refuses it.
    /// </summary>
    [Fact]
    public async Task Whatever_is_refused_over_a_value_of_no_scalar_type_is_refused_by_the_server()
    {
        var token = TestContext.Current.CancellationToken;
        var definitions = OpaqueSweep.Uses.Select((u, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {u.Body};")).ToList();
        var warned = RefusedModules.Warned(OpaqueSweep.Table, definitions, 170);
        await server.RequireAsync();
        List<int> refused = [.. Enumerable.Range(0, definitions.Count).Where(i => server.CanRead(definitions[i], OpaqueSweep.JsonColumns) && warned.ContainsKey(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")))];
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(server.WithTypesItHas(OpaqueSweep.Table), token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.OnlyErrors(session, [.. refused.Select(i => definitions[i])], token);

        Assert.Empty(refused.Where((_, k) => errors[k] is null).Select(i => $"{definitions[i]} haruspex {warned[string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")]}"));
        Assert.InRange(refused.Count, definitions.Count / 10, definitions.Count - OpaqueSweep.Operands.Length);
    }

    [Fact]
    public void Every_row_has_a_call_of_each_number_of_arguments_and_every_function_a_row_or_a_place_in_the_list_without()
    {
        var called = ArgumentCalls.All.Select(c => (c.Function, c.Distinct, c.Count)).ToHashSet();
        var rows = ArgumentTypes.All.SelectMany(r => Enumerable.Range(r.Least, r.Most - r.Least + 1).Select(n => (r.Function, r.Distinct, n))).ToList();
        Assert.Equal(rows.Count, rows.Distinct().Count());
        Assert.DoesNotContain(rows, r => !called.Contains(r));
        Assert.Empty(called.Except(rows));

        var without = BuiltInFunctions.All.Where(f => f.Form != FunctionForm.Rowset && !f.Name.StartsWith("@@", StringComparison.Ordinal) && ArgumentTypes.All.All(r => r.Function != f)).Select(f => f.Name);
        Assert.Equal(WithoutARow.Order(StringComparer.Ordinal), without.Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Asserts that the server refuses with the same error each call of <see cref="Single"/> that haruspex warns of, but those left out,
    /// and gives which were compared and what the server said.
    /// </summary>
    private async Task<(List<int> Kept, IReadOnlyList<string?> Errors)> Compared(DatabaseSession session, HashSet<string> without, string where, CancellationToken token)
    {
        var (forms, warned) = Single.Value;
        var kept = Enumerable.Range(0, forms.Count).Where(i => !without.Contains(forms[i].Call.Text) && server.CanRead(forms[i].Written, Columns)).ToList();
        var errors = await RefusedModules.EachStatement(session, [.. kept.Select(i => Select(forms[i].Written))], token);
        var differences = kept.Zip(errors).Where(e => warned[e.First] is not null && !Agrees(warned[e.First], e.Second))
            .Select(e => $"{forms[e.First].Written}: haruspex {warned[e.First]}, SQL Server {e.Second ?? "takes it"}").ToList();
        Assert.True(differences.Count == 0, $"{differences.Count} of {kept.Count} differ at {where}:\n" + string.Join("\n", differences.Take(100)));
        return (kept, errors);
    }

    /// <summary>A line of <see cref="Unsaid"/> with only the types the server has, or nothing where it has none of them.</summary>
    private string OfTypesItHas(string line)
    {
        var at = line.IndexOf(": ", StringComparison.Ordinal) + 2;
        var types = server.Those(line[at..].Split(", "));
        return types.Length == 0 ? "" : line[..at] + string.Join(", ", types);
    }

    /// <summary>An argument, as <see cref="Unsaid"/> names it. Every argument of the functions that take any number of one type answers alike.</summary>
    private static string Place(ArgumentCall call, int argument) => call.Function == ScalarFunctions.Greatest || call.Function == ScalarFunctions.Least ? $"{call.Function.Code}, any argument" : string.Create(CultureInfo.InvariantCulture, $"{call.Function.Code} of {call.Count}, argument {argument}");

    private static string Select(string call) => call.StartsWith("REGEXP_LIKE", StringComparison.Ordinal) ? $"SELECT 1 AS z FROM dbo.g WHERE {call};" : $"SELECT {call} AS z FROM dbo.g;";

    /// <summary>The call with each argument in turn a column of each type, and NULL.</summary>
    private static IEnumerable<Form> Varied(ArgumentCall call)
    {
        var parts = call.Parts;
        for (var k = 1; k < parts.Length; k += 2)
        {
            foreach (var type in Types.Append(Null))
                yield return new Form(call, (k + 1) / 2, type, string.Concat(parts.Select((p, i) => i == k ? Column(type) : p)));
        }
    }

    private static IEnumerable<Form> Paired(ArgumentCall call)
    {
        var parts = call.Parts;
        return from k in Enumerable.Range(0, parts.Length / 2)
               from j in Enumerable.Range(0, parts.Length / 2)
               where k < j
               from first in Beside
               from second in Beside
               select new Form(call, k + 1, first, string.Concat(parts.Select((p, i) => i == (2 * k) + 1 ? Column(first) : i == (2 * j) + 1 ? Column(second) : p)));
    }

    private static string Column(string type) => type == Null ? Null : string.Create(CultureInfo.InvariantCulture, $"c{Array.IndexOf(Types, type)}");

    private static List<string?> Said(List<Form> forms)
    {
        var said = new string?[forms.Count];
        Parallel.ForEach(Enumerable.Range(0, forms.Count).Chunk(1000), some =>
        {
            var warned = RefusedModules.Warned(Table, some.Select(i => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {Select(forms[i].Written)}")), 170);
            foreach (var i in some)
                said[i] = warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"));
        });
        return [.. said];
    }

    private static bool Agrees(string? said, string? error) => said == error || (said == "257 or 260" && error is "257" or "260");

    /// <summary>A call with an argument of it given a type, or two.</summary>
    private sealed record Form(ArgumentCall Call, int Argument, string Type, string Written);
}
