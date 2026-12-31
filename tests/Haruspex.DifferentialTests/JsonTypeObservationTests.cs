using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The SQL type of JSON built here and of what it goes through: <c>json</c> where a value of that type goes in, and a string
/// otherwise. A value of the type <c>json</c> nests as JSON whatever it goes through, so the inferencer asks this before any rule
/// for JSON held as text. Observed on SQL Server 2025 RTM-CU10, which is the first to have the type, at levels 130 to 170.
/// </summary>
/// <remarks>
/// No test here, or anywhere else, may assign <c>json_modify</c> of a <c>json</c> column to a <c>json</c> variable from a table's
/// rows (<c>SELECT @x = json_modify(t.j, '$.a', 1) FROM t</c>, bare or inside <c>ISNULL</c> or <c>COALESCE</c>): on SQL Server 2025
/// RTM-CU10 it ends the server's process, and every test that shares the server fails with it. <c>json_modify</c> in a select
/// list, in <c>SELECT … INTO</c> or in a table variable is safe.
/// </remarks>
public class JsonTypeObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [130, 140, 150, 160, 170];

    private const string Table = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, j json NOT NULL, jn json NULL, c nvarchar(max) NOT NULL, s nvarchar(100) NOT NULL);
        INSERT dbo.t VALUES (1, N'{"a":{"b":1}}', NULL, N'{"a":{"b":1}}', N'{"a":1}'), (2, N'{"a":{"b":1}}', N'[]', N'{"a":[2]}', N'{"a":1}');
        """;

    /// <summary>A session in a new database holding the table, which the caller disposes of with the database.</summary>
    private async Task<(ScratchDatabase Database, ScratchSession Session)> OpenAsync()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var database = await server.ScratchAsync();
        var session = await database.SessionAsync(TestContext.Current.CancellationToken);
        await Answer(session, Table);
        return (database, session);
    }

    private static async Task<string?> Answer(ScratchSession session, string batch)
    {
        await using var command = session.Command(batch);
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }

    /// <summary>What <paramref name="query"/> returns in its one row and column at every level, which must be the same at each.</summary>
    private async Task<string?> AtEveryLevel(ScratchSession session, string query)
    {
        var answers = new List<string?>();
        foreach (var level in server.Levels([.. Levels]))
        {
            await Answer(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            answers.Add(await Answer(session, query));
        }

        return Assert.Single(answers.Distinct());
    }

    /// <summary>The type of the column <c>SELECT … INTO</c> makes of <paramref name="expression"/> over the table's rows.</summary>
    private static string TypeOf(string expression) => $"""
        DROP TABLE IF EXISTS #made;
        SELECT {expression} AS v INTO #made FROM dbo.t AS t;
        SELECT CONCAT(TYPE_NAME(c.system_type_id), IIF(c.max_length = -1, ' max', '')) FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
        """;

    [Fact]
    public async Task A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var json in (string[])
        [
            "json_object('a': t.j)", "json_array(t.j)", "json_object('a': t.id, 'b': t.c, 'c': t.j)", "json_object('a': t.jn ABSENT ON NULL)",
            "json_object('a': CAST(NULL AS json))", "json_object('a': json_object('b': t.j))", "json_object('a': json_array(t.id RETURNING json))",
            "json_object('a': (SELECT t.j))", "json_object('a': json_query(t.j))", "json_object('a': json_modify(t.j, '$.z', 1))",
            "json_object('a': ISNULL(t.jn, N'[]'))", "json_object('a': CASE WHEN t.id < 3 THEN t.j ELSE t.c END)",
            "(SELECT json_object('a': d.v) FROM (SELECT json_object('b': t.j) AS v) AS d)",
            "(SELECT json_arrayagg(z.j) FROM dbo.t AS z)", "(SELECT json_objectagg(z.s: z.j) FROM dbo.t AS z WHERE z.id = 1)",
        ])
        {
            Assert.Equal((json, "json max"), (json, await AtEveryLevel(session, TypeOf(json))));
        }

        foreach (var text in (string[])
        [
            "json_object('a': t.id)", "json_object('a': NULL)", "json_object()", "json_array()", "json_object('a': json_object('b': t.id))",
            "json_object('a': json_query(t.c))", "json_object('a': CAST(t.j AS nvarchar(max)))", "json_object('a': json_value(t.j, '$.a.b'))",
            "json_object('a': (SELECT t.j AS b FOR JSON PATH))", "(SELECT json_object('a': d.v) FROM (SELECT json_object('b': t.id) AS v) AS d)",
            "(SELECT json_arrayagg(z.id) FROM dbo.t AS z)", "json_object('a': CAST(N'[1,2]' AS vector(2)))",
        ])
        {
            Assert.Equal((text, "nvarchar max"), (text, await AtEveryLevel(session, TypeOf(text))));
        }
    }

    [Fact]
    public async Task Json_query_and_json_modify_follow_their_document_and_openjson_gives_a_column_its_declared_type()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var (expression, type) in ((string, string)[])
        [
            ("json_query(t.j, '$.a')", "json max"), ("json_query(CASE WHEN t.id < 3 THEN t.j ELSE t.c END)", "json max"),
            ("json_query(json_object('a': t.j))", "json max"), ("json_query(t.c)", "nvarchar max"), ("json_query(t.s)", "nvarchar"),
            ("json_modify(t.j, '$.z', t.c)", "json max"), ("json_modify(json_object('a': t.j), '$.z', 1)", "json max"),
            ("json_modify(t.c, '$.z', 1)", "nvarchar max"), ("json_modify(json_object('a': t.id), '$.z', 1)", "nvarchar max"),
            ("(SELECT o.v FROM OPENJSON(t.c) WITH (v json '$') AS o)", "json max"),
            ("(SELECT o.v FROM OPENJSON(t.j) WITH (v nvarchar(max) '$' AS JSON) AS o)", "nvarchar max"),
        ])
        {
            Assert.Equal((expression, type), (expression, await AtEveryLevel(session, TypeOf(expression))));
        }
    }

    [Fact]
    public async Task Openjson_parses_a_string_into_a_json_column_and_gives_null_for_null_an_object_or_an_array()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var (value, nested) in ((string, string)[])
        [
            ("\"[1]\"", "{\"a\":[1]}"), ("\"{\\\"b\\\":1}\"", "{\"a\":{\"b\":1}}"), ("null", "{\"a\":null}"), ("[1]", "{\"a\":null}"), ("{\"b\":1}", "{\"a\":null}"),
        ])
        {
            Assert.Equal((value, nested), (value, await AtEveryLevel(session, Read(value))));
        }

        // Any other string, a number and true aren't documents the type takes.
        foreach (var value in (string[])["\"zz\"", "\"5\"", "\"\"", "5", "true"])
            Assert.Equal((value, 13609), (value, (await Assert.ThrowsAsync<SqlException>(() => Answer(session, Read(value)))).Number));

        static string Read(string value) => $$"""SELECT json_object('a': o.v) FROM OPENJSON(N'{"k":{{value}}}') WITH (v json '$.k') AS o;""";
    }

    [Fact]
    public async Task One_json_value_makes_a_case_a_coalesce_and_a_union_all_json_and_datalength_of_it_an_int()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var json in (string[])
        [
            "CASE WHEN t.id < 2 THEN t.j ELSE json_object('z': t.id) END", "CASE WHEN t.id < 2 THEN json_object('z': t.id) ELSE t.j END",
            "CASE WHEN t.id < 2 THEN json_object('a': t.j) END", "CASE WHEN t.id < 2 THEN json_object('a': t.j) ELSE N'[]' END",
            "IIF(t.id < 2, (SELECT t.id AS z FOR JSON PATH), t.j)", "COALESCE(json_object('a': t.j), N'[]')", "COALESCE(json_object('a': t.id), t.j)",
            "ISNULL(json_object('a': t.j), N'[]')",
            "(SELECT TOP (1) d.v FROM (SELECT json_object('a': t.j) AS v UNION ALL SELECT N'[]') AS d)",
        ])
        {
            Assert.Equal((json, "json max"), (json, await AtEveryLevel(session, TypeOf(json))));
            Assert.Equal((json, "int"), (json, await AtEveryLevel(session, TypeOf($"DATALENGTH({json})"))));
        }
    }

    [Fact]
    public async Task Datalength_of_a_case_of_a_constructor_without_a_json_value_is_a_bigint()
    {
        await using var database = await server.ScratchAsync();
        await using var session = await database.SessionAsync(TestContext.Current.CancellationToken);
        await Answer(session, "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY);");

        Assert.Equal("bigint", await AtEveryLevel(session, TypeOf("DATALENGTH(CASE WHEN t.id < 2 THEN json_object('a': t.id) END)")));
    }

    [Fact]
    public async Task A_choice_of_the_type_json_nests_as_json_in_a_constructor_and_in_for_json()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var choice in (string[])
        [
            "CASE WHEN t.id < 3 THEN json_object('a': t.j) END", "CASE WHEN t.id < 3 THEN json_object('a': t.j) ELSE N'[]' END",
            "CASE WHEN t.id > 3 THEN json_object('a': t.j) ELSE N'[]' END", "IIF(t.id < 3, json_array(t.j), NULL)",
            "COALESCE(json_object('a': t.j), N'[]')", "CASE WHEN t.id < 2 THEN t.j ELSE json_object('z': t.id) END",
            "CASE WHEN t.id < 2 THEN json_object('z': t.id) ELSE t.j END", "CASE WHEN t.id < 2 THEN json_query(t.j) ELSE (SELECT t.id AS z FOR JSON PATH) END",
            "CASE WHEN t.id < 2 THEN json_modify(t.j, '$.z', 1) ELSE json_object('z': t.id) END", "CASE WHEN t.id < 2 THEN json_object('a': 1 RETURNING json) ELSE json_object('z': t.id) END",
        ])
        {
            // OPENJSON's type is 4 for an array and 5 for an object; 1 is a string, which JSON held as text would be.
            foreach (var nested in (string[])[$"json_object('x': {choice})", $"(SELECT {choice} AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)"])
            {
                Assert.Equal((nested, "2"), (nested, await AtEveryLevel(session, $"""
                    SELECT COUNT(*) FROM (SELECT CAST({nested} AS nvarchar(max)) AS v FROM dbo.t AS t) AS d CROSS APPLY OPENJSON(d.v) AS o WHERE o.[key] = 'x' AND o.[type] IN (4, 5);
                    """)));
            }
        }
    }

    /// <summary>The choices of a <c>json</c> value and the column <c>o.v</c>, each way round where the server takes both.</summary>
    private static readonly string[] Choices =
    [
        "CASE WHEN t.id < 2 THEN t.j ELSE o.v END", "CASE WHEN t.id < 2 THEN o.v ELSE t.j END", "IIF(t.id < 2, t.j, o.v)", "CHOOSE(t.id, t.j, o.v)", "CHOOSE(t.id, o.v, t.j)",
        "COALESCE(t.jn, o.v)", "COALESCE(o.v, t.j)", "ISNULL(t.jn, o.v)", "ISNULL(CAST(NULL AS json), o.v)", "CASE WHEN 1 = 2 THEN t.j ELSE o.v END", "json_query(CASE WHEN t.id < 2 THEN t.j ELSE o.v END)",
        "(SELECT STRING_AGG(CAST(d.v AS nvarchar(max)), N'') FROM (SELECT t.j AS v UNION ALL SELECT o.v) AS d)",
    ];

    /// <summary>The choices but the last, whose value is of a UNION ALL and is read as text.</summary>
    private static IEnumerable<string> Expressions => Choices.SkipLast(1);

    [Fact]
    public async Task Text_of_any_type_or_a_vector_beside_json_is_converted_to_json_whichever_comes_first()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        await Answer(session, "CREATE TYPE dbo.words FROM nvarchar(30);");
        string[] types = ["char(30)", "varchar(30)", "varchar(max)", "nchar(30)", "nvarchar(30)", "nvarchar(max)", "dbo.words", "vector(2)"];
        foreach (var (type, i) in types.Select((t, i) => (t, i)))
            await Answer(session, $"CREATE TABLE dbo.o{i} (v {type} NULL); INSERT dbo.o{i} VALUES ('[1,2]');");

        foreach (var level in server.Levels([.. Levels]))
        {
            await Answer(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var (type, i) in types.Select((t, i) => (t, i)))
            {
                string Made(string expression) => TypeOf(expression).Replace("FROM dbo.t AS t;", $"FROM dbo.t AS t CROSS JOIN dbo.o{i} AS o;", StringComparison.Ordinal);
                foreach (var choice in Expressions.Concat(["(SELECT TOP (1) d.v FROM (SELECT t.j AS v UNION ALL SELECT o.v) AS d)", "(SELECT TOP (1) d.v FROM (SELECT o.v UNION ALL SELECT t.j) AS d)"]))
                {
                    // OPENJSON's type is 4 for an array and 5 for an object; 1 is a string, which JSON held as text would be.
                    var kinds = await Answer(session, $"SELECT STRING_AGG(k.[type], ',') FROM dbo.t AS t CROSS JOIN dbo.o{i} AS o CROSS APPLY OPENJSON(CAST(json_object('x': {choice}) AS nvarchar(max))) AS k;");
                    Assert.Equal((level, type, choice, true), (level, type, choice, kinds is "4,4" or "4,5" or "5,4" or "5,5"));
                    Assert.Equal((level, type, choice, "json max"), (level, type, choice, await Answer(session, Made(choice))));
                    Assert.Equal((level, type, choice, "int"), (level, type, choice, await Answer(session, Made($"DATALENGTH({choice})"))));
                }
            }
        }
    }

    [Fact]
    public async Task Text_that_is_not_json_beside_json_is_an_error_whatever_reads_it_and_never_null()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        string[] texts = ["N'zz'", "N''", "N'5'", "N'null'", "N'\"a\"'"];
        foreach (var (text, i) in texts.Select((t, i) => (t, i)))
            await Answer(session, $"CREATE TABLE dbo.o{i} (v nvarchar(max) NULL); INSERT dbo.o{i} VALUES ({text});");

        string[] reads = ["{0}", "json_object('x': {0})", "(SELECT {0} AS x FOR JSON PATH)", "TRY_CAST({0} AS json)", "TRY_CAST({0} AS nvarchar(max))", "json_query({0})", "DATALENGTH({0})"];
        foreach (var level in server.Levels([.. Levels]))
        {
            await Answer(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var options in (string[])["ON", "OFF"])
            {
                await Answer(session, $"SET ANSI_WARNINGS {options}; SET ARITHABORT {options};");
                foreach (var (text, i) in texts.Select((t, i) => (t, i)))
                {
                    // One text is read in every way, and the others as they are.
                    foreach (var value in Expressions.SelectMany(c => (i == 0 ? reads : reads[..1]).Select(r => r.Replace("{0}", c, StringComparison.Ordinal))).Append(Choices[^1]))
                    {
                        var error = await Record.ExceptionAsync(() => Answer(session, $"SELECT MAX(CAST(z.v AS nvarchar(max))) FROM (SELECT {value} AS v FROM dbo.t AS t CROSS JOIN dbo.o{i} AS o) AS z;"));
                        Assert.Equal((level, options, text, value, 13609), (level, options, text, value, (error as SqlException)?.Number));
                    }
                }
            }
        }
    }

    [Fact]
    public async Task Any_other_type_beside_json_is_refused_and_so_is_isnull_of_text_and_json()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var type in (string[])["int", "bit", "float", "date", "uniqueidentifier", "varbinary(30)", "varbinary(max)", "text", "ntext", "image", "xml", "sql_variant", "hierarchyid", "geography"])
        {
            await Answer(session, $"DROP TABLE IF EXISTS dbo.o; CREATE TABLE dbo.o (v {type} NULL);");
            foreach (var choice in Choices)
                Assert.Equal((type, choice, 206), (type, choice, (await Assert.ThrowsAsync<SqlException>(() => Answer(session, $"SELECT {choice} AS v FROM dbo.t AS t CROSS JOIN dbo.o AS o;"))).Number));
        }

        Assert.Equal(257, (await Assert.ThrowsAsync<SqlException>(() => Answer(session, "SELECT ISNULL(t.c, t.j) FROM dbo.t AS t;"))).Number);
    }

    [Fact]
    public async Task A_path_to_an_item_that_closes_up_over_a_null_finds_the_one_after_it()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        // The first item is NULL and left out, so the path finds the one after it, whatever that holds.
        const string None = "json_query(CASE WHEN t.id = 9 THEN json_object('z': 1) END)";
        foreach (var (read, found) in new[]
        {
            ($"json_query(json_array({None}, t.j), '$[0]')", """{"a":{"b":1}}"""),
            ($"json_query(json_array({None}, json_query(t.c)), '$[0]')", """{"a":{"b":1}}"""),
            ($"(SELECT o.v FROM OPENJSON(json_array({None}, t.j)) WITH (v nvarchar(max) '$' AS JSON) AS o)", """{"a":{"b":1}}"""),
            ($"(SELECT o.[key] FROM OPENJSON(json_array({None}, t.j), '$[0]') AS o)", "a"),
        })
        {
            Assert.Equal((read, found), (read, await AtEveryLevel(session, $"SELECT CAST({read} AS nvarchar(max)) FROM dbo.t AS t WHERE t.id = 1;")));
        }
    }

    private const string Text = "json_object('z': 1)";

    [Fact]
    public async Task Openjson_of_a_constructor_held_as_text_gives_an_array_s_element_and_no_object_it_opens()
    {
        await using var database = await server.ScratchAsync();
        await using var session = await database.SessionAsync(TestContext.Current.CancellationToken);

        foreach (var (document, found) in new[]
        {
            (Text, "NULL"),
            ($"json_object('k': {Text}), '$.k'", "NULL"),
            ($"json_array({Text}), '$[0]'", "NULL"),
            ($"json_array({Text})", """{"z":1}"""),
        })
        {
            Assert.Equal((document, found), (document, await AtEveryLevel(session, $"SELECT ISNULL(CAST(o.v AS nvarchar(max)), N'NULL') FROM OPENJSON({document}) WITH (v nvarchar(max) '$' AS JSON) AS o;")));
        }

        var refused = await Assert.ThrowsAsync<SqlException>(() => Answer(session, $"SELECT o.v FROM OPENJSON({Text}) WITH (v nvarchar(max) 'strict $' AS JSON) AS o;"));
        Assert.Equal(13608, refused.Number);
    }

    [Fact]
    public async Task Openjson_gives_the_object_it_opens_as_json_only_from_the_type_json()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var (document, found) in new[]
        {
            (Text, "NULL"),
            ($"json_object('k': {Text}), '$.k'", "NULL"),
            ($"json_array({Text}), '$[0]'", "NULL"),
            ($"json_array({Text})", """{"z":1}"""),
            ("json_object('z': 1 RETURNING json)", """{"z":1}"""),
            ("json_array(json_object('z': 1) RETURNING json), 'strict $[0]'", """{"z":1}"""),
        })
        {
            foreach (var declared in new[] { "nvarchar(max)", "json" })
                Assert.Equal((document, declared, found), (document, declared, await AtEveryLevel(session, $"SELECT ISNULL(CAST(o.v AS nvarchar(max)), N'NULL') FROM OPENJSON({document}) WITH (v {declared} '$' AS JSON) AS o;")));
        }
    }

    private const string OutOfRange = """
        CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY, j json NOT NULL, jn json NULL, v vector(2) NOT NULL, f float NOT NULL, r real NOT NULL, x sql_variant NOT NULL);
        INSERT dbo.w VALUES (1, N'{"a":1}', NULL, '[1e35,2]', 1e35, 1e35, CAST(1e35 AS float));
        """;

    private const string OptionsOff = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;";

    private static string FromW(string expression) => $"SELECT CAST({expression} AS nvarchar(max)) FROM dbo.w AS w;";

    /// <summary>Asserts that each expression is an overflow by default, and gives what is beside it with the caller's options off.</summary>
    private async Task AssertOutOfRange(ScratchSession session, (string Expression, string Off)[] given)
    {
        foreach (var (expression, _) in given)
            Assert.Equal((expression, 8115), (expression, (await Assert.ThrowsAsync<SqlException>(() => Answer(session, FromW(expression)))).Number));
        await Answer(session, OptionsOff);
        foreach (var level in server.Levels([.. Levels]))
        {
            await Answer(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            foreach (var (expression, off) in given)
                Assert.Equal((level, expression, off), (level, expression, await Answer(session, FromW(expression))));
        }
    }

    // json writes a float, a real and each item of a vector as a decimal of 10 places, and one past that range is left out with the
    // caller's ANSI_WARNINGS and ARITHABORT off.
    [Fact]
    public async Task A_number_past_the_range_of_json_is_left_out_of_what_is_of_the_type_json()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        await Answer(session, OutOfRange);
        await Answer(session, "CREATE FUNCTION dbo.held (@i int) RETURNS json AS BEGIN RETURN (SELECT v FROM dbo.w WHERE id = @i); END");

        // Beside JSON held as text a vector is written as its own text, which keeps every item, and so is a float in a constructor
        // that is nvarchar(max).
        Assert.Equal("[1.0000000e+035,2.0000000e+000]", await AtEveryLevel(session, FromW("CASE WHEN w.id = 9 THEN json_array(1) ELSE w.v END")));
        Assert.Equal("[[1.0000000e+035,2.0000000e+000],1.000000000000000e+035]", await AtEveryLevel(session, FromW("json_array(w.v, w.f)")));

        await AssertOutOfRange(session,
        [
            ("CASE WHEN w.id = 9 THEN w.j ELSE w.v END", "[2.0000000000]"),
            ("IIF(w.id = 1, w.v, w.j)", "[2.0000000000]"),
            ("CHOOSE(1, w.v, w.j)", "[2.0000000000]"),
            ("COALESCE(w.v, w.j)", "[2.0000000000]"),
            ("ISNULL(w.jn, w.v)", "[2.0000000000]"),
            ("json_query(CASE WHEN w.id = 9 THEN json_object('b': w.j) ELSE w.v END)", "[2.0000000000]"),
            ("(SELECT TOP (1) d.v FROM (SELECT w.v AS v UNION ALL SELECT w.j WHERE 1 = 0) AS d)", "[2.0000000000]"),
            ("dbo.held(w.id)", "[2.0000000000]"),
            ("json_array(w.v, w.j)", """[[2.0000000000],{"a":1}]"""),
            ("json_object('x': w.v, 'y': w.j)", """{"x":[2.0000000000],"y":{"a":1}}"""),
            ("json_array(w.f, 1, w.j)", """[1,{"a":1}]"""),
            ("json_array(w.r, 1 RETURNING json)", "[1]"),
            ("json_array(w.f RETURNING json)", "[]"),
            ("json_array(w.f, 1, NULL NULL ON NULL RETURNING json)", "[1,null]"),
            ("json_array(w.x, 1, w.j)", """[1,{"a":1}]"""),
        ]);
    }

    // Only a number in the last key that would be written is run here. With a key written after it the document is corrupt (13643), and
    // reading that may end the connection, so no test that shares a server may run one. json_value of a key after the number is NULL there.
    [Fact]
    public async Task Json_object_of_the_type_json_leaves_out_the_key_of_a_number_past_its_range()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        await Answer(session, OutOfRange);

        await AssertOutOfRange(session,
        [
            ("json_object('k': w.f RETURNING json)", "{}"),
            ("json_object('a': 1, 'k': w.r ABSENT ON NULL RETURNING json)", """{"a":1}"""),
            ("json_object('j': w.j, 'k': w.f)", """{"j":{"a":1}}"""),
            ("json_object('j': w.j, 'k': w.x)", """{"j":{"a":1}}"""),
            ("json_array(json_object('j': w.j, 'k': w.f), 1)", """[{"j":{"a":1}},1]"""),
            ("ISNULL(json_value(json_object('j': w.j, 'k': w.f), '$.k'), N'none')", "none"),
        ]);
    }

    [Fact]
    public async Task Json_modify_of_the_type_json_does_not_write_a_number_past_its_range()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;
        await Answer(session, OutOfRange);
        Assert.Equal("""{"b":1,"x":1.000000000000000e+035}""", await AtEveryLevel(session, FromW("json_modify(json_object('b': 1), '$.x', w.f)")));

        await AssertOutOfRange(session,
        [
            ("json_modify(json_object('b': w.j), '$.x', w.f)", """{"b":{"a":1},"x":null}"""),
            ("json_modify(json_object('b': w.j), '$.b', w.f)", """{"b":{"a":1}}"""),
            ("json_modify(json_object('b': w.j), 'strict $.b', w.r)", """{"b":{"a":1}}"""),
            ("json_modify(json_array(w.j, 1), '$[1]', w.f)", """[{"a":1},1]"""),
        ]);
    }
}
