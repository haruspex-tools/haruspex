using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A parameter whose JSON is inferred from what the procedure reads, through the generated function: the schema refuses a value
/// only where a read certain to run fails on it, or no read keeps it, and every value it accepts reaches the server as the caller
/// wrote it (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md).
/// </summary>
public partial class MssqlFunctionTests
{
    private const string PlaceLines = """
        CREATE PROCEDURE outlet.place_lines @lines nvarchar(max) AS
        SET NOCOUNT ON;
        DECLARE @kept TABLE (order_id int NULL, sku varchar(20) NOT NULL, qty smallint NULL);
        INSERT @kept (order_id, sku, qty)
        SELECT order_id, sku, qty FROM OPENJSON(@lines) WITH (order_id int '$.orderId', sku varchar(20) 'strict $.sku', qty smallint '$.qty');
        SELECT COUNT(*) AS kept FROM @kept;
        """;

    private static Dictionary<string, object?> Line(string sku, int? qty = null) =>
        qty is null ? Params(("sku", sku)) : Params(("sku", sku), ("qty", qty));

    [Fact]
    public async Task An_inferred_parameter_takes_an_object_or_an_array_of_objects_and_the_empty_array_and_object()
    {
        // The empty object gives OPENJSON no row, so the strict read of sku never runs on it, and it keeps nothing.
        var responses = await Run(Module(PlaceLines), [PlaceLines],
            new GeneratedFunctions.Call("array", "placeLines", Params(("lines", new[] { Line("a", 2), Line("b") }))),
            new GeneratedFunctions.Call("object", "placeLines", Params(("lines", Line("a")))),
            new GeneratedFunctions.Call("empty array", "placeLines", Params(("lines", Array.Empty<object>()))),
            new GeneratedFunctions.Call("empty object", "placeLines", Params(("lines", Params()))));

        Assert.All(responses, r => Assert.Null(r.Error));
        Assert.Equal([2, 1, 0, 0], responses.Select(r => r.Value!.Value[0].GetProperty("kept").GetInt32()));
    }

    [Fact]
    public async Task An_inferred_parameter_refuses_what_a_read_certain_to_run_fails_on_or_no_read_keeps()
    {
        // An object with a key but no sku makes a row, which fails the strict read of sku (13608); so does an array's empty object;
        // orderID is not orderId, which no read names (keys are
        // case-sensitive); and a boolean fails the smallint column's conversion (245).
        var responses = await Run(Module(PlaceLines), [PlaceLines],
            new GeneratedFunctions.Call("no sku", "placeLines", Params(("lines", Params(("qty", 1)))), Db: "untouchable"),
            new GeneratedFunctions.Call("an empty line", "placeLines", Params(("lines", new[] { Params() })), Db: "untouchable"),
            new GeneratedFunctions.Call("a key in another case", "placeLines", Params(("lines", Params(("sku", "a"), ("orderID", 3)))), Db: "untouchable"),
            new GeneratedFunctions.Call("a boolean quantity", "placeLines", Params(("lines", Params(("sku", "a"), ("qty", true)))), Db: "untouchable"));

        Assert.All(responses, r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
    }

    [Fact]
    public async Task A_list_of_plain_values_is_taken_and_the_other_keys_keep_their_types()
    {
        const string Tagged = """
            CREATE PROCEDURE outlet.read_tags @item nvarchar(max) AS
            SET NOCOUNT ON;
            SELECT tag FROM OPENJSON(@item, '$.tags') WITH (tag varchar(20) '$');
            SELECT name FROM OPENJSON(@item) WITH (name varchar(20) '$.name');
            """;
        const string Ids = "CREATE PROCEDURE outlet.read_ids @ids nvarchar(max) AS SELECT id FROM OPENJSON(@ids) WITH (id int '$');";

        var responses = await Run(Module(Tagged, Ids), [Tagged, Ids],
            new GeneratedFunctions.Call("a list", "readIds", Params(("ids", Enumerable.Range(1, 2)))),
            new GeneratedFunctions.Call("a key's list", "readTags", Params(("item", Params(("name", "a"), ("tags", "x y".Split(' ')))))),
            new GeneratedFunctions.Call("a scalar in the list's place", "readTags", Params(("item", Params(("tags", "x")))), Db: "untouchable"),
            new GeneratedFunctions.Call("a name that is an object", "readTags", Params(("item", Params(("name", Params())))), Db: "untouchable"));

        Assert.All(responses.Take(2), r => Assert.Null(r.Error));
        Assert.Equal([1, 2], responses[0].Value!.Value.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()));
        Assert.Contains("\"tag\":\"x\"", responses[1].Value!.Value.GetRawText().Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.All(responses.Skip(2), r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
    }

    /// <summary>An array whose items are read themselves and by a key takes plain values and the object the key's column describes, and no more.</summary>
    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("json")]
    public async Task A_list_read_itself_and_by_a_key_takes_plain_values_and_the_object_and_refuses_what_is_lost(string type)
    {
        var parts = $"CREATE PROCEDURE outlet.read_parts @parts {type} AS SELECT id, n FROM OPENJSON(@parts) WITH (id int '$', n varchar(3) '$.n');";
        static Dictionary<string, object?> Named(string n) => Params(("n", n));
        object[] taken = [new object[] { 1, 2 }, new object?[] { 1, Named("abc"), null }, Named("abc")];
        object[] refused =
        [
            new object[] { Named("abcdef") },
            new object[] { Params(("n", "abc"), ("z", 1)) },
            new object[] { 1, new object[] { 2 } },
            new object[] { true },
            Named("abcdef"),
            Params(("n", "abc"), ("z", 1)),
        ];

        var responses = await Run(Module(parts), [parts], [
            .. taken.Select((p, i) => new GeneratedFunctions.Call($"taken {i}", "readParts", Params(("parts", p)))),
            .. refused.Select((p, i) => new GeneratedFunctions.Call($"refused {i}", "readParts", Params(("parts", p)), Db: "untouchable")),
        ]);

        Assert.All(responses.Take(taken.Length), r => Assert.Null(r.Error));
        Assert.Equal([1, 2], responses[0].Value!.Value.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()));
        Assert.Equal("abc", responses[1].Value!.Value[1].GetProperty("n").GetString());
        Assert.All(responses.Skip(taken.Length), r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
    }

    /// <summary>
    /// A key a <c>vector(2)</c> column reads takes an array of two numbers, or a string that holds one, and the server keeps each. What the server fails on is
    /// refused before the call, but for a string that holds no such array.
    /// </summary>
    [Fact]
    public async Task A_key_a_vector_column_reads_takes_an_array_of_its_dimensions_and_refuses_what_the_server_fails_on()
    {
        const string Near = """
            CREATE PROCEDURE outlet.read_place @place nvarchar(max) AS
            SELECT CAST(spot AS varchar(max)) AS spot, name FROM OPENJSON(@place) WITH (spot vector(2) '$.spot', name varchar(9) '$.name');
            """;
        object?[] taken = [new[] { 1.5, -200 }, "[1.5,-200]", new[] { 340282356779733623858607532500980858880d, 1e-50 }, null];
        object[] refused = [new[] { 1.5 }, new[] { 1.5, 2, 3 }, Array.Empty<double>(), new object?[] { 1, null }, new object[] { "1", 2 }, new[] { 3.5e38, 1 }, 1, true, Params(), Params(("a", 1))];

        var responses = await Run(Module(Near), [Near], [
            .. taken.Select((v, i) => new GeneratedFunctions.Call($"taken {i}", "readPlace", Params(("place", Params(("spot", v), ("name", "a")))))),
            .. refused.Select((v, i) => new GeneratedFunctions.Call($"refused {i}", "readPlace", Params(("place", Params(("spot", v)))), Db: "untouchable")),
            new GeneratedFunctions.Call("a string of no array", "readPlace", Params(("place", Params(("spot", "x"))))),
        ]);

        Assert.All(responses.Take(taken.Length), r => Assert.Null(r.Error));
        const string Kept = "[1.5000000e+000,-2.0000000e+002]";
        Assert.Equal([Kept, Kept, "[3.4028235e+038,0.0000000e+000]", null], responses.Take(taken.Length).Select(r => r.Value!.Value[0].GetProperty("spot").GetString()));
        Assert.All(responses.Skip(taken.Length).Take(refused.Length), r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
        Assert.NotNull(responses[^1].Error);
        Assert.NotEqual("HaruspexParameterError", responses[^1].Error!.Name);
    }

    /// <summary>A column <c>AS JSON</c> at <c>'$'</c> returns an item that is an object or an array, and loses a plain one, which is refused.</summary>
    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("json")]
    public async Task A_list_read_as_json_and_by_a_key_takes_objects_and_arrays_and_refuses_plain_values(string type)
    {
        var parts = $"CREATE PROCEDURE outlet.read_parts @parts {type} AS SELECT c, n FROM OPENJSON(@parts) WITH (c nvarchar(max) '$' AS JSON, n int '$.n');";

        var responses = await Run(Module(parts), [parts],
            new GeneratedFunctions.Call("an array and an object", "readParts", Params(("parts", new object[] { new object[] { 1 }, Params(("z", 1)) }))),
            new GeneratedFunctions.Call("plain values", "readParts", Params(("parts", new object[] { 1, "s" })), Db: "untouchable"));

        Assert.Null(responses[0].Error);
        Assert.Equal(["[1]", "{\"z\":1}"], responses[0].Value!.Value.EnumerateArray().Select(r => r.GetProperty("c").GetRawText().Replace("\\\"", "\"", StringComparison.Ordinal).Trim('"')));
        Assert.Equal("HaruspexParameterError", responses[1].Error?.Name);
    }

    [Fact]
    public async Task A_key_of_an_object_kept_whole_is_taken_as_any_json_and_kept_as_it_was_sent()
    {
        const string Log = """
            CREATE PROCEDURE outlet.log_event @event nvarchar(max) AS
            SELECT kind, qty, JSON_QUERY(@event) AS whole FROM OPENJSON(@event) WITH (kind varchar(3) '$.kind', qty int '$.qty');
            """;

        var responses = await Run(Module(Log), [Log],
            new GeneratedFunctions.Call("a longer string", "logEvent", Params(("event", Params(("kind", "received"))))),
            new GeneratedFunctions.Call("an object", "logEvent", Params(("event", Params(("kind", Params(("name", "received"))), ("qty", Enumerable.Range(1, 1)))))),
            new GeneratedFunctions.Call("a boolean the int column fails on", "logEvent", Params(("event", Params(("qty", true)))), Db: "untouchable"));

        Assert.All(responses.Take(2), r => Assert.Null(r.Error));
        Assert.Contains("received", responses[0].Value!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("received", responses[1].Value!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("HaruspexParameterError", responses[2].Error?.Name);
    }

    /// <summary>
    /// A procedure that first tests that its list isn't empty stores a label cut to its column, as one that doesn't test it does, so the longer label is
    /// refused before it is sent.
    /// </summary>
    [Fact]
    public async Task A_list_tested_for_a_row_before_it_is_stored_still_refuses_what_its_columns_cut()
    {
        const string AddLabels = """
            CREATE PROCEDURE outlet.add_labels @labels nvarchar(max) AS
            BEGIN
              IF NOT EXISTS (SELECT NULL FROM OPENJSON(@labels)) RETURN;
              DECLARE @kept TABLE (id int NOT NULL, label nvarchar(5) NOT NULL);
              INSERT @kept (id, label) SELECT c.id, c.label FROM OPENJSON(@labels) WITH (id int, label nvarchar(5)) AS c;
              SELECT id, label FROM @kept;
            END
            """;
        static object[] Labels(string label) => [Params(("id", 1), ("label", label))];

        var responses = await Run(Module(AddLabels), [AddLabels],
            new GeneratedFunctions.Call("a label that fits", "addLabels", Params(("labels", Labels("abcde")))),
            new GeneratedFunctions.Call("a longer label", "addLabels", Params(("labels", Labels("abcdefg"))), Db: "untouchable"));

        Assert.Null(responses[0].Error);
        Assert.Contains("abcde", responses[0].Value!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("HaruspexParameterError", responses[1].Error?.Name);

        // Sent as it is, the server cuts it without an error.
        var sent = await ObservedCall.Run(server, [Schema, AddLabels], "EXEC outlet.add_labels N'[{\"id\":1,\"label\":\"abcdefg\"}]';");
        Assert.Contains("abcde", sent.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("abcdef", sent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_strict_read_under_top_requires_nothing_and_the_server_agrees()
    {
        const string FirstSku = """
            CREATE PROCEDURE outlet.first_sku @lines nvarchar(max) AS
            SELECT TOP (1) sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
            """;

        // Observed: TOP (1) stops before the second row, whose sku is missing, so the strict read never fails on it.
        var response = Assert.Single(await Run(Module(FirstSku), [FirstSku], new GeneratedFunctions.Call("second lacks sku", "firstSku", Params(("lines", new object[] { Line("a"), Params() })))));

        Assert.Null(response.Error);
        Assert.Equal("a", response.Value!.Value[0].GetProperty("sku").GetString());
    }

    [Fact]
    public async Task Lax_reads_alone_take_the_empty_object_and_the_empty_array()
    {
        const string ReadText = """
            CREATE PROCEDURE outlet.read_text @note nvarchar(max) AS
            SELECT text FROM OPENJSON(@note) WITH (text nvarchar(20) '$.text');
            """;

        var responses = await Run(Module(ReadText), [ReadText],
            new GeneratedFunctions.Call("empty object", "readText", Params(("note", Params()))),
            new GeneratedFunctions.Call("empty array", "readText", Params(("note", Array.Empty<object>()))));

        Assert.All(responses, r => Assert.Null(r.Error));
    }

    private const string ReadTotal = """
        CREATE PROCEDURE outlet.read_total @counts nvarchar(max) AS
        SELECT CONVERT(varchar(30), total) AS total FROM OPENJSON(@counts) WITH (total bigint '$.total');
        """;

    [Fact]
    public async Task A_bigint_past_two_to_the_53_is_refused_as_a_number_and_taken_as_its_digits()
    {
        // 2^53 + 1 is no JavaScript number: parsed, it is 2^53, which JSON.stringify would send as another value. As a string of its
        // digits, the column converts it exactly (observed in A_with_column_converts_a_value_from_its_json_text).
        var responses = await Run(Module(ReadTotal), [ReadTotal],
            new GeneratedFunctions.Call("number", "readTotal", Params(("counts", Params(("total", 9007199254740993L)))), Db: "untouchable"),
            new GeneratedFunctions.Call("digits", "readTotal", Params(("counts", Params(("total", "9007199254740993"))))),
            new GeneratedFunctions.Call("largest safe", "readTotal", Params(("counts", Params(("total", 9007199254740991L))))));

        Assert.Equal("HaruspexParameterError", responses[0].Error?.Name);
        Assert.Null(responses[1].Error);
        Assert.Equal("9007199254740993", responses[1].Value!.Value[0].GetProperty("total").GetString());
        Assert.Null(responses[2].Error);
        Assert.Equal("9007199254740991", responses[2].Value!.Value[0].GetProperty("total").GetString());
    }

    /// <summary>Five of <c>é</c>, ten bytes in UTF-8.</summary>
    private const string FiveE = "\u00e9\u00e9\u00e9\u00e9\u00e9";

    [Fact]
    public async Task A_utf8_varchar_column_s_strings_it_keeps_are_never_refused()
    {
        const string ReadLabel = """
            CREATE PROCEDURE outlet.read_label @label nvarchar(max) AS
            SELECT label, DATALENGTH(label) AS bytes FROM OPENJSON(@label) WITH (label varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8 '$.label');
            """;

        // varchar(10) counts bytes: five é are ten bytes of UTF-8, kept whole, and ten a are ten. The schema counts UTF-16 units,
        // so it takes both; it also takes ten é, which the column cuts, which only moves that loss to the server.
        var responses = await Run(Module(ReadLabel), [ReadLabel],
            new GeneratedFunctions.Call("five é", "readLabel", Params(("label", Params(("label", FiveE))))),
            new GeneratedFunctions.Call("ten a", "readLabel", Params(("label", Params(("label", "aaaaaaaaaa"))))));

        Assert.All(responses, r => Assert.Null(r.Error));
        Assert.Equal([FiveE, "aaaaaaaaaa"], responses.Select(r => r.Value!.Value[0].GetProperty("label").GetString()));
        Assert.Equal([10, 10], responses.Select(r => r.Value!.Value[0].GetProperty("bytes").GetInt32()));
    }

    private const string ReadTag = """
        CREATE PROCEDURE outlet.read_tag @tags nvarchar(max) AS
        SELECT label, JSON_VALUE(@tags, '$.name') AS name FROM OPENJSON(@tags) WITH (label nvarchar(5) '$.label');
        """;

    /// <summary>Repeats a character outside the Basic Multilingual Plane: one code point, two UTF-16 code units.</summary>
    private static string Seedlings(int count) => string.Concat(Enumerable.Repeat("\U0001F331", count));

    [Fact]
    public async Task A_string_in_inferred_json_of_more_code_units_than_its_read_keeps_is_refused_and_one_that_fits_arrives()
    {
        // Three are six code units, which nvarchar(5) cuts in the middle of the third; 2,001 are 4,002, which JSON_VALUE reads as NULL.
        // Zod's .max would take both, since it counts code points.
        var responses = await Run(Module(ReadTag), [ReadTag],
            new GeneratedFunctions.Call("three", "readTag", Params(("tags", Params(("label", Seedlings(3))))), Db: "untouchable"),
            new GeneratedFunctions.Call("2,001", "readTag", Params(("tags", Params(("name", Seedlings(2001))))), Db: "untouchable"),
            new GeneratedFunctions.Call("two and a letter, and 2,000", "readTag", Params(("tags", Params(("label", Seedlings(2) + "a"), ("name", Seedlings(2000)))))));

        Assert.Equal(["HaruspexParameterError", "HaruspexParameterError"], responses.Take(2).Select(r => r.Error?.Name));
        Assert.Null(responses[2].Error);
        Assert.Equal(Seedlings(2) + "a", responses[2].Value!.Value[0].GetProperty("label").GetString());
        Assert.Equal(Seedlings(2000), responses[2].Value!.Value[0].GetProperty("name").GetString());
    }

    private const string TagCrate = """
        CREATE PROCEDURE outlet.tag_crate @tags nvarchar(max) AS
        SELECT size, fragile, zone FROM OPENJSON(@tags) WITH (size varchar(3) '$.size', fragile varchar(4) '$.fragile', zone varchar(5) '$.zone');
        """;

    [Theory]
    [InlineData("size", 1234)]
    [InlineData("size", -123)]
    [InlineData("size", true)]
    [InlineData("fragile", false)]
    [InlineData("zone", 1234567)]
    [InlineData("zone", -12345)]
    [InlineData("zone", 0.1 + 0.2)]
    public async Task A_number_or_boolean_in_inferred_json_whose_text_its_read_would_cut_is_refused(string key, object value)
    {
        var responses = await Run(Module(TagCrate), [TagCrate], new GeneratedFunctions.Call("cut", "tagCrate", Params(("tags", Params((key, value)))), Db: "untouchable"));

        Assert.Equal("HaruspexParameterError", Assert.Single(responses).Error?.Name);
    }

    [Fact]
    public async Task A_number_or_boolean_in_inferred_json_whose_text_fits_its_read_arrives_whole()
    {
        var responses = await Run(Module(TagCrate), [TagCrate],
            new GeneratedFunctions.Call("fits", "tagCrate", Params(("tags", new[] { Params(("size", -12), ("fragile", true), ("zone", false)), Params(("size", 1.5), ("fragile", 1234), ("zone", -1234)) }))));

        var rows = Assert.Single(responses).Value!.Value;
        Assert.Equal(["-12", "true", "false"], rows[0].EnumerateObject().Select(p => p.Value.GetString()));
        Assert.Equal(["1.5", "1234", "-1234"], rows[1].EnumerateObject().Select(p => p.Value.GetString()));
    }

    /// <summary>
    /// A key read as text of three characters, and as an <c>int</c> only in one branch: what neither read keeps is refused before it is sent, though the
    /// server takes each and stores it cut (<c>A_key_read_as_text_and_perhaps_as_another_type_is_cut_without_an_error</c>).
    /// </summary>
    [Fact]
    public async Task A_value_no_read_of_a_key_keeps_is_refused_where_another_type_reads_it_too()
    {
        const string MarkCrate = """
            CREATE PROCEDURE outlet.mark_crate @mark nvarchar(max), @numbered bit = 0 AS
            SELECT code FROM OPENJSON(@mark) WITH (code varchar(3) '$.code');
            IF @numbered = 1 SELECT number FROM OPENJSON(@mark) WITH (number int '$.code');
            """;

        var responses = await Run(Module(MarkCrate), [MarkCrate],
            new GeneratedFunctions.Call("a boolean", "markCrate", Params(("mark", Params(("code", true)))), Db: "untouchable"),
            new GeneratedFunctions.Call("a longer fraction", "markCrate", Params(("mark", Params(("code", 1.005)))), Db: "untouchable"),
            new GeneratedFunctions.Call("past an int", "markCrate", Params(("mark", Params(("code", 12345678901)))), Db: "untouchable"),
            new GeneratedFunctions.Call("an int", "markCrate", Params(("mark", Params(("code", 1234567))), ("numbered", true))),
            new GeneratedFunctions.Call("three characters", "markCrate", Params(("mark", Params(("code", 1.5))))));

        Assert.All(responses.Take(3), r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
        Assert.All(responses.Skip(3), r => Assert.Null(r.Error));
        Assert.Contains("1234567", responses[3].Value!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("1.5", responses[4].Value!.Value.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Each pair of column types that reads one key, the first certain to run and the second only where a flag says so, and each value: the
    /// function refuses it only where the certain read fails on it, or neither read gives it back whole, as the server shows. Where every read
    /// is text of a length, a whole number or a <c>uniqueidentifier</c>, and one is text, it refuses every value neither keeps.
    /// </summary>
    [Fact]
    public async Task A_number_or_boolean_is_refused_only_where_no_read_of_its_key_keeps_it()
    {
        string[] types = ["varchar", "varchar(3)", "nvarchar(4)", "char(5)", "nvarchar(10)", "tinyint", "int", "bigint", "decimal(5,2)", "money", "float", "real", "bit", "date", "uniqueidentifier", "varbinary(20)", "xml"];
        string[] exact = ["varchar", "varchar(3)", "nvarchar(4)", "char(5)", "nvarchar(10)", "tinyint", "int", "bigint", "uniqueidentifier"];
        object[] values = [true, false, 1, 12, -12, 300, 1234, 1234567, 12345678901, 0.5, 1.5, 1.005];
        var token = TestContext.Current.CancellationToken;
        var pairs = (from first in types from second in types where first != second select (First: first, Second: second)).ToList();
        string[] procedures =
        [
            .. pairs.Select((p, i) => $"""
                CREATE PROCEDURE outlet.read_{i} @p nvarchar(max), @more bit = 0 AS
                SELECT a FROM OPENJSON(@p) WITH (a {p.First} '$.a');
                IF @more = 1 SELECT a FROM OPENJSON(@p) WITH (a {p.Second} '$.a');
                """),
        ];

        // The function's refusal needs no server: a connection it touches says that it accepted the value.
        var responses = await Run(Module(procedures), [],
            [.. from i in Enumerable.Range(0, pairs.Count) from value in values select new GeneratedFunctions.Call($"{i} {Json(value)}", $"read{i}", Params(("p", Params(("a", value)))), Db: "untouchable")]);
        var refused = responses.Where(r => r.Error?.Name == "HaruspexParameterError").Select(r => r.Name).ToHashSet(StringComparer.Ordinal);

        // What each type keeps, as the server gives it back: null where it fails.
        await using var scratch = await server.ScratchAsync();
        await using var session = await scratch.SessionAsync(token);
        var kept = new Dictionary<(string Type, string Value), bool?>();
        foreach (var type in types)
        {
            foreach (var value in values.Select(Json))
            {
#pragma warning disable CA2100 // The test's own SQL.
                await using var command = session.Command($"SELECT CASE WHEN {Whole(type, value)} THEN 1 ELSE 0 END AS a FROM OPENJSON(N'{{\"a\":{value}}}') WITH (a {type} '$.a');");
#pragma warning restore CA2100
                var outcome = await ObservedCall.Read(command, errorsAsMessages: false, token);
                kept[(type, value)] = outcome.Error is null ? outcome.Sets[0] == "a: 1" : null;
            }
        }

        var wrong = new List<string>();
        foreach (var ((first, second), i) in pairs.Select((p, i) => (p, i)))
        {
            foreach (var value in values.Select(Json))
            {
                var some = kept[(first, value)] is { } mine && (mine || kept[(second, value)] == true);
                var none = kept[(first, value)] != true && kept[(second, value)] != true;
                var says = refused.Contains($"{i} {value}");
                if (says && some)
                    wrong.Add($"{first} and {second}: {value} is refused, though a read keeps it");
                if (!says && none && exact.Contains(first) && exact.Contains(second) && (first + second).Contains("char", StringComparison.Ordinal))
                    wrong.Add($"{first} and {second}: {value} is accepted, though no read keeps it");
            }
        }

        Assert.Equal(pairs.Count * values.Length, responses.Count);
        Assert.Contains(kept.Values, k => k is null);
        Assert.Empty(wrong);
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// The condition that column <c>a</c> of <paramref name="type"/> holds <paramref name="value"/>, a boolean or a number, whole: as its text, as an equal
    /// number, or as the bit that says it. No read of a number as bytes or a date is one that gives it back.
    /// </summary>
    private static string Whole(string type, string value) => type switch
    {
        "xml" => $"CONVERT(nvarchar(max), a) = N'{value}'",
        "bit" => value switch { "true" => "a = 1", "false" => "a = 0", _ => $"CONVERT(decimal(20, 4), a) = {value}" },
        "varbinary(20)" or "date" or "uniqueidentifier" => "a IS NULL",
        _ when type.Contains("char", StringComparison.Ordinal) => $"RTRIM(a) = N'{value}'",
        "float" or "real" => value is "true" or "false" ? "a IS NULL" : $"a = CONVERT({type}, {value})",
        _ => value is "true" or "false" ? "a IS NULL" : $"a = CONVERT(decimal(20, 4), {value})",
    };

    /// <summary>A value's characters are escaped, so a code page that lacks them keeps them; a key is sent as written, so it loses them and its path finds nothing, without an error.</summary>
    [Theory]
    [InlineData("Latin1_General_CI_AS", "varchar(60)", """[{"named":null,"plain":"\u65E5"}]""")]
    [InlineData("Latin1_General_CI_AS", "varchar(max)", """[{"named":null,"plain":"\u65E5"}]""")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", "varchar(60)", """[{"named":"\u65E5","plain":"\u65E5"}]""")]
    public async Task A_key_of_json_sent_to_a_varchar_loses_what_the_code_page_lacks_and_a_value_does_not(string collation, string type, string expected)
    {
        var keyed = $"CREATE PROCEDURE outlet.keyed @doc {type} AS SELECT JSON_VALUE(@doc, N'$.\"名\"') AS named, JSON_VALUE(@doc, N'$.plain') AS plain;";
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync(collation);
        await database.ExecuteAsync("CREATE SCHEMA outlet;", token);

        var response = Assert.Single(await GeneratedFunctions.RunAsync(
            server,
            Module(keyed),
            [keyed],
            [new("keyed", "keyed", Params(("doc", Params(("名", "日"), ("plain", "日")))))],
            token,
            committed: database));

        Assert.Null(response.Error);
        Assert.Equal(expected, JsonSerializer.Serialize(response.Value));
    }
}
