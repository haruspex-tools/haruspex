using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Whether anything haruspex takes for a string, by how it is written, is something else to SQL Server: every function whose collation it follows, with each clause and with a value of each
/// type for each argument in turn, beside two strings whose collations conflict only where the value is one too
/// (docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md).
/// </summary>
public partial class CollationSweepObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TYPE dbo.alias FROM int;
        GO
        CREATE TABLE dbo.t (id int NOT NULL, a varchar(20) COLLATE Latin1_General_CI_AI NOT NULL, k varchar(20) COLLATE Latin1_General_CS_AS NULL);
        GO
        CREATE TABLE dbo.o (
            i int NULL, big bigint NULL, yes bit NULL, dc decimal(9, 2) NULL, fl float NULL, mo money NULL, al dbo.alias NULL,
            da date NULL, dt datetime NULL, d2 datetime2 NULL, dz datetimeoffset NULL, ti time NULL,
            u uniqueidentifier NULL, vb varbinary(9) NULL, vm varbinary(max) NULL, rv rowversion, im image NULL,
            x xml NULL, sv sql_variant NULL, h hierarchyid NULL, g geography NULL,
            c char(3) NULL, v varchar(9) NULL, n nvarchar(9) NULL, m varchar(max) NULL, nm nvarchar(max) NULL, tx text NULL, nt ntext NULL);
        GO
        CREATE TABLE dbo.j (js json NULL, ve vector(3) NULL);
        GO
        CREATE VIEW dbo.nothing AS SELECT NULL AS n;
        """;

    /// <summary>
    /// The tables above as the server can make them: on 2022 <c>dbo.j</c> has neither of its columns, so whatever reads one is refused, and says nothing
    /// against what haruspex says of it.
    /// </summary>
    private string Tables => server.Has(ServerFeature.JsonType) ? Schema : Schema.Replace("js json NULL, ve vector(3) NULL", "none int NULL", StringComparison.Ordinal);

    private const string From = " FROM dbo.t AS t CROSS JOIN dbo.o AS o CROSS JOIN dbo.j AS j CROSS JOIN dbo.nothing AS w CROSS JOIN (SELECT NULL AS n) AS d";

    /// <summary>The fewest kinds of value a function takes, of those in <see cref="Values"/>, for what it gives to be known whatever it is given.</summary>
    private const int FewestTaken = 10;

    /// <summary>A value of each type, and each way a <c>NULL</c> stands.</summary>
    private static readonly string[] Values =
    [
        "o.i", "o.big", "o.yes", "o.dc", "o.fl", "o.mo", "o.al", "o.da", "o.dt", "o.d2", "o.dz", "o.ti", "o.u", "o.vb", "o.vm", "o.rv", "o.im", "o.x", "o.sv", "o.h", "o.g", "o.c", "o.v", "o.n", "o.m", "o.nm", "o.tx", "o.nt",
        "j.js", "j.ve", "NULL", "d.n", "w.n", "(SELECT NULL)", "1", "0x01",
    ];

    /// <summary>
    /// Each function whose collation haruspex follows, in each form and with each clause its syntax has. What stands between angle brackets is replaced by each value in turn. A
    /// <c>RETURNING</c> with nothing before it is left out: ScriptDom doesn't parse it, so haruspex reads no module of such a project.
    /// </summary>
    private static readonly (BuiltInFunction Function, string[] Calls)[] Functions =
    [
        (ScalarFunctions.Format, ["FORMAT(<1>, <'x'>)", "FORMAT(<1>, <'x'>, <'en-US'>)"]),
        (ScalarFunctions.DbName, ["DB_NAME()", "DB_NAME(<1>)"]),
        (ScalarFunctions.UserName, ["USER_NAME()", "USER_NAME(<1>)"]),
        (ScalarFunctions.SuserSname, ["SUSER_SNAME()", "SUSER_SNAME(<0x01>)"]),
        (ScalarFunctions.ObjectName, ["OBJECT_NAME(<1>)", "OBJECT_NAME(<1>, <1>)"]),
        (ScalarFunctions.SchemaName, ["SCHEMA_NAME()", "SCHEMA_NAME(<1>)"]),
        (ScalarFunctions.ErrorMessage, ["ERROR_MESSAGE()"]),
        (ScalarFunctions.ErrorProcedure, ["ERROR_PROCEDURE()"]),
        (ScalarFunctions.HostName, ["HOST_NAME()"]),
        (ScalarFunctions.AppName, ["APP_NAME()"]),
        (ScalarFunctions.CurrentUser, ["CURRENT_USER"]),
        (ScalarFunctions.DateName, ["DATENAME(day, <o.da>)", "DATENAME(tzoffset, <o.dz>)"]),
        (ScalarFunctions.CharOf, ["CHAR(<65>)"]),
        (ScalarFunctions.NcharOf, ["NCHAR(<65>)"]),
        (ScalarFunctions.Str, ["STR(<1>)", "STR(<1>, <9>)", "STR(<1>, <9>, <1>)"]),
        (ScalarFunctions.Space, ["SPACE(<1>)"]),
        (ScalarFunctions.FormatMessage, ["FORMATMESSAGE(<'x'>)", "FORMATMESSAGE(<'%s'>, <'x'>)", "FORMATMESSAGE(<50001>, <1>)"]),
        (ScalarFunctions.ParseName, ["PARSENAME(<'x'>, <1>)"]),
        (ScalarFunctions.JsonObject,
        [
            "JSON_OBJECT()", "JSON_OBJECT(<'k'>: <1>)", "JSON_OBJECT(<'k'>: <1> NULL ON NULL)", "JSON_OBJECT(<'k'>: <1> ABSENT ON NULL)", "JSON_OBJECT(<'k'>: <1> RETURNING json)",
            "JSON_OBJECT(<'k'>: <1> ABSENT ON NULL RETURNING json)",
        ]),
        (ScalarFunctions.JsonArray,
        [
            "JSON_ARRAY()", "JSON_ARRAY(<1>)", "JSON_ARRAY(<1>, <'x'>)", "JSON_ARRAY(<1> NULL ON NULL)", "JSON_ARRAY(<1> ABSENT ON NULL)", "JSON_ARRAY(<1> RETURNING json)",
            "JSON_ARRAY(<1>, <'x'> NULL ON NULL RETURNING json)",
        ]),
        (ScalarFunctions.Upper, ["UPPER(<'x'>)"]),
        (ScalarFunctions.Lower, ["LOWER(<'x'>)"]),
        (ScalarFunctions.Left, ["LEFT(<'x'>, <1>)"]),
        (ScalarFunctions.Right, ["RIGHT(<'x'>, <1>)"]),
        (ScalarFunctions.Substring, ["SUBSTRING(<'x'>, <1>)", "SUBSTRING(<'x'>, <1>, <1>)"]),
        (ScalarFunctions.Reverse, ["REVERSE(<'x'>)"]),
        (ScalarFunctions.Replicate, ["REPLICATE(<'x'>, <1>)"]),
        (ScalarFunctions.Soundex, ["SOUNDEX(<'x'>)"]),
        (AggregateFunctions.Min, ["MIN(<'x'>)", "MIN(DISTINCT <'x'>)"]),
        (AggregateFunctions.Max, ["MAX(<'x'>)", "MAX(DISTINCT <'x'>)"]),
        (WindowFunctions.Min, ["MIN(<'x'>) OVER ()", "MIN(<'x'>) OVER (PARTITION BY t.id ORDER BY t.id)"]),
        (WindowFunctions.Max, ["MAX(<'x'>) OVER ()", "MAX(<'x'>) OVER (PARTITION BY t.id ORDER BY t.id)"]),
        (WindowFunctions.FirstValue, ["FIRST_VALUE(<'x'>) OVER (ORDER BY t.id)", "FIRST_VALUE(<'x'>) IGNORE NULLS OVER (ORDER BY t.id)", "FIRST_VALUE(<'x'>) RESPECT NULLS OVER (ORDER BY t.id)"]),
        (WindowFunctions.LastValue, ["LAST_VALUE(<'x'>) OVER (ORDER BY t.id)", "LAST_VALUE(<'x'>) IGNORE NULLS OVER (ORDER BY t.id)"]),
        (WindowFunctions.Lag, ["LAG(<'x'>) OVER (ORDER BY t.id)", "LAG(<'x'>, <1>, <'y'>) OVER (ORDER BY t.id)", "LAG(<'x'>, <1>, <'y'>) IGNORE NULLS OVER (ORDER BY t.id)"]),
        (WindowFunctions.Lead, ["LEAD(<'x'>) OVER (ORDER BY t.id)", "LEAD(<'x'>, <1>, <'y'>) OVER (ORDER BY t.id)", "LEAD(<'x'>, <1>, <'y'>) IGNORE NULLS OVER (ORDER BY t.id)"]),
        (ScalarFunctions.CharIndex, ["CHARINDEX(<'x'>, <'y'>)", "CHARINDEX(<'x'>, <'y'>, <1>)"]),
        (ScalarFunctions.PatIndex, ["PATINDEX(<'x'>, <'y'>)"]),
        (ScalarFunctions.Difference, ["DIFFERENCE(<'x'>, <'y'>)"]),
        (ScalarFunctions.Replace, ["REPLACE(<'x'>, <'y'>, <'z'>)"]),
        (ScalarFunctions.Translate, ["TRANSLATE(<'x'>, <'y'>, <'z'>)"]),
        (ScalarFunctions.Stuff, ["STUFF(<'x'>, <1>, <1>, <'y'>)"]),
        (ScalarFunctions.Trim, ["TRIM(<'x'>)", "TRIM(<'x'> FROM <'y'>)", "TRIM(LEADING <'x'> FROM <'y'>)", "TRIM(TRAILING <'x'> FROM <'y'>)", "TRIM(BOTH <'x'> FROM <'y'>)"]),
        (ScalarFunctions.LTrim, ["LTRIM(<'x'>)", "LTRIM(<'x'>, <'y'>)"]),
        (ScalarFunctions.RTrim, ["RTRIM(<'x'>)", "RTRIM(<'x'>, <'y'>)"]),
        (ScalarFunctions.Greatest, ["GREATEST(<'x'>)", "GREATEST(<'x'>, <'y'>)", "GREATEST(<o.i>, <o.v>, <o.n>)"]),
        (ScalarFunctions.Least, ["LEAST(<'x'>)", "LEAST(<'x'>, <'y'>)", "LEAST(<o.i>, <o.v>, <o.n>)"]),
        (ScalarFunctions.EditDistance, ["EDIT_DISTANCE(<'x'>, <'y'>)", "EDIT_DISTANCE(<'x'>, <'y'>, <1>)"]),
        (ScalarFunctions.RegexpReplace, ["REGEXP_REPLACE(<'x'>, <'y'>)", "REGEXP_REPLACE(<'x'>, <'y'>, <'z'>)", "REGEXP_REPLACE(<'x'>, <'y'>, <'z'>, <1>, <0>, <'i'>)"]),
        (ScalarFunctions.RegexpSubstr, ["REGEXP_SUBSTR(<'x'>, <'y'>)", "REGEXP_SUBSTR(<'x'>, <'y'>, <1>, <1>, <'i'>, <0>)"]),
        (ScalarFunctions.RegexpCount, ["REGEXP_COUNT(<'x'>, <'y'>)", "REGEXP_COUNT(<'x'>, <'y'>, <1>, <'i'>)"]),
        (AggregateFunctions.StringAgg, ["STRING_AGG(<'x'>, <','>)", "STRING_AGG(<'x'>, <','>) WITHIN GROUP (ORDER BY t.id)"]),
        (ScalarFunctions.JsonValue, ["JSON_VALUE(<'{}'>, <'$.x'>)", "JSON_VALUE(<'{}'>, <'$.x'> RETURNING int)", "JSON_VALUE(<'{}'>, <'$.x'> RETURNING varchar(9))"]),
        (ScalarFunctions.Concat, ["CONCAT(<'x'>, <'y'>)", "CONCAT(<o.i>, <o.vb>)"]),
        (ScalarFunctions.ConcatWithSeparator, ["CONCAT_WS(<','>, <'x'>, <'y'>)"]),
        (ScalarFunctions.JsonQuery, ["JSON_QUERY(<'{}'>)", "JSON_QUERY(<'{}'>, <'$.x'>)", "JSON_QUERY(<'{}'>, <'$.x'> WITH ARRAY WRAPPER)"]),
        (ScalarFunctions.JsonModify, ["JSON_MODIFY(<'{}'>, <'$.x'>, <1>)"]),
        (ScalarFunctions.QuoteName, ["QUOTENAME(<'x'>)", "QUOTENAME(<'x'>, <'['>)"]),
        (ScalarFunctions.StringEscape, ["STRING_ESCAPE(<'x'>, <'json'>)"]),
    ];

    /// <summary>What else is made of other values, and has the collation of one of them.</summary>
    private static readonly string[] Others =
    [
        "<'x'>", "(<'x'>)", "<'x'> + <'y'>", "<o.v> + <o.n>", "ISNULL(<'x'>, <'y'>)", "COALESCE(<'x'>, <'y'>)", "NULLIF(<'x'>, <'y'>)", "IIF(t.id = 1, <'x'>, <'y'>)", "CHOOSE(t.id, <'x'>, <'y'>)", "CASE t.id WHEN 1 THEN <'x'> ELSE <'y'> END",
        "CAST(<'x'> AS varchar(9))", "CONVERT(nvarchar(max), <'x'>)", "TRY_CAST(<'x'> AS varchar(9))", "TRY_CONVERT(char(3), <'x'>, <1>)", "CAST(<'x'> AS text)", "(SELECT <'x'>)", "(SELECT <'x'> UNION ALL SELECT <'y'>)",
        "(SELECT TOP (1) i.z FROM (VALUES (<'x'>), (<'y'>)) AS i (z))", "(SELECT <'x'> AS z FOR JSON PATH)", "(SELECT <'x'> AS z FOR XML PATH)", "(SELECT <'x'> AS z FOR XML PATH, TYPE)",
    ];

    /// <summary>Every function whose collation is followed is in the sweep, but for <c>REGEXP_LIKE</c>, which is a condition and no value, and so is every clause a call may have.</summary>
    [Fact]
    public void The_sweep_has_every_function_whose_collation_is_followed_and_every_clause_of_a_call()
    {
        Assert.Equal(
            BuiltInFunctions.All.Where(f => OperandCollations.RuleOf(f) is not null && f != ScalarFunctions.RegexpLike).Select(f => f.Code).Order(StringComparer.Ordinal),
            Functions.Select(f => f.Function.Code).Order(StringComparer.Ordinal));
        Assert.Subset(Functions.Select(f => f.Function).ToHashSet(), OperandCollations.GiveText.ToHashSet());

        string[] written = ["OVER (", "DISTINCT ", "WITHIN GROUP (", "IGNORE NULLS", "LEADING ", ">: <", " ON NULL", "RETURNING ", "WITH ARRAY WRAPPER"];
        Assert.All(written, clause => Assert.Contains(Functions.SelectMany(f => f.Calls), c => c.Contains(clause, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("SELECT CASE t.id WHEN 1 THEN {0} WHEN 2 THEN t.a ELSE t.k END AS r{1}", "SELECT CASE COUNT(*) WHEN 1 THEN {0} WHEN 2 THEN MIN(t.a) ELSE MIN(t.k) END AS r{1}")]
    [InlineData("SELECT {0} AS r{1} UNION SELECT t.a FROM dbo.t AS t UNION SELECT t.k FROM dbo.t AS t", "SELECT {0} AS r{1} UNION SELECT t.a FROM dbo.t AS t UNION SELECT t.k FROM dbo.t AS t")]
    public async Task Nothing_said_to_conflict_as_a_string_is_something_else_to_the_server(string place, string aggregated)
    {
        List<string> statements =
        [
            .. from function in Functions
               from call in function.Calls
               from value in Written(call)
               select In(AggregateFunctions.All.Contains(function.Function) ? aggregated : place, value),
            .. from other in Others
               from value in Written(other)
               select In(place, value),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");

        // EDIT_DISTANCE is there only with this on, and on 2022 not at all.
        if (server.Has(ServerFeature.PreviewFeatures))
            await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;", token);
        foreach (var batch in Tables.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170);

        var wrong = statements
            .Select((s, i) => (Statement: s, Said: warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), Error: errors[i]))
            .Where(c => c.Said is not null && c.Error is null)
            .Select(c => $"{c.Statement} haruspex {c.Said}, SQL Server takes it")
            .ToList();
        TestContext.Current.SendDiagnosticMessage($"{statements.Count} statements, {errors.Count(e => e is null)} taken by SQL Server, {warned.Count} warned of, {wrong.Count} wrongly.");
        Assert.True(wrong.Count == 0, $"Of {statements.Count}, {wrong.Count} are warned of wrongly:\n{string.Join('\n', wrong)}");

        // The literal itself has them conflict, so what else the statements read doesn't hide it.
        var literal = statements.IndexOf(In(place, "'x'"));
        Assert.Equal(errors[literal], Assert.IsType<string>(warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{literal}"))));
    }

    /// <summary>
    /// Every call the server takes of a function said to give a string whatever it is given gives one, at each level: the type of the column a view of it has. Each function is there, and takes
    /// values of enough types for that to say something, a string and a <c>NULL</c> among them, and each clause is taken at some level.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_function_said_to_give_a_string_whatever_it_is_given_gives_nothing_else(int level)
    {
        var calls = Functions
            .Where(f => OperandCollations.GiveText.Contains(f.Function))
            .SelectMany(f => f.Calls.SelectMany(form => With(form).Select(w => (f.Function, Form: form, w.Value, w.Call))))
            .ToList();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Tables.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var some in calls.Select((c, i) => (c.Call, At: i)).Chunk(200))
        {
            var views = some.Select(c => $"BEGIN TRY EXEC (N'CREATE VIEW dbo.made{c.At.ToString(CultureInfo.InvariantCulture)} AS SELECT {c.Call.Replace("'", "''", StringComparison.Ordinal)} AS r{From};'); END TRY BEGIN CATCH END CATCH;");
            await scratch.ExecuteAsync(string.Join('\n', views), token);
        }

        var given = new Dictionary<int, string>();
        await using (var session = await scratch.SessionAsync(token))
        await using (var command = session.Command("SELECT CAST(SUBSTRING(v.name, 5, 9) AS int), TYPE_NAME(c.system_type_id) FROM sys.views AS v JOIN sys.columns AS c ON c.object_id = v.object_id WHERE v.name LIKE 'made%';"))
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                given.Add(reader.GetInt32(0), reader.GetString(1));
        }

        var taken = calls.Select((c, i) => (c.Function, c.Form, c.Value, c.Call, Type: given.GetValueOrDefault(i))).Where(c => c.Type is not null).ToList();
        Assert.DoesNotContain(taken, c => c.Type is not ("char" or "varchar" or "nchar" or "nvarchar"));

        Assert.Equal(OperandCollations.GiveText.Where(server.Has).Select(f => f.Code).Order(StringComparer.Ordinal), taken.Select(c => c.Function.Code).Distinct().Order(StringComparer.Ordinal));
        Assert.All(taken.GroupBy(c => c.Function), function =>
        {
            var values = function.Select(c => c.Value).OfType<string>().ToHashSet();
            Assert.True(values.Count >= FewestTaken, $"{function.Key.Code} takes a value of {values.Count} kinds alone at {level}.");
            Assert.Contains("NULL", values);

            // A column that is only NULL has no type for STRING_AGG, which the server refuses.
            Assert.Equal(function.Key != AggregateFunctions.StringAgg, values.Contains("d.n"));
        });
        if (level == 170)
            Assert.Empty(calls.Select(c => c.Form).Except(taken.Select(c => c.Form)));
    }

    private static string In(string place, string value) => string.Format(CultureInfo.InvariantCulture, place, value, From) + ";";

    private static IEnumerable<string> Written(string call) => With(call).Select(w => w.Call);

    /// <summary><paramref name="call"/> as it is, and with each value in place of each argument in turn.</summary>
    private static IEnumerable<(string? Value, string Call)> With(string call)
    {
        yield return (null, Argument().Replace(call, "$1"));
        for (var at = 0; at < Argument().Count(call); at++)
        {
            foreach (var value in Values)
            {
                var ordinal = 0;
                yield return (value, Argument().Replace(call, m => ordinal++ == at ? value : m.Groups[1].Value));
            }
        }
    }

    [GeneratedRegex("<([^>]*)>")]
    private static partial Regex Argument();
}
