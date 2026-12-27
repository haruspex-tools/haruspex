using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A parameter declared to hold JSON of a schema that allows a value a read certain to run fails on: HAR2107 names the value, the
/// read and the remedies, and the declaration still wins. Silent wherever the read may not run, the schema can't say, or the column
/// may convert the value. Why: docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md. That each value
/// named fails the call, and each remedy makes it return, is observed in <c>DeclaredContradictionObservationTests</c>.
/// </summary>
public class DeclaredContradictionTests
{
    /// <summary>
    /// Infers <paramref name="sql"/> (<c>dbo.p</c> and anything it calls), with its parameter <c>@p</c> declared to hold
    /// <paramref name="schema"/> in the config file, and the callers' <paramref name="session"/> declared there when given.
    /// </summary>
    private static Outcome<IrDocument> Run(string sql, string schema, string parameter = "dbo.p.@p", string? session = null)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", sql);
        dir.File("schemas/p.schema.json", schema);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.DoesNotContain(project.Diagnostics, d => d.IsError);
        var config = $$"""{ {{(session is null ? "" : $"\"session\": {session}, ")}}"parameters": { "{{parameter}}": { "jsonSchema": "schemas/p.schema.json" } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return project.Infer(project.Procedures, read.Expected());
    }

    /// <summary>The messages of the run's HAR2107 warnings, in order.</summary>
    private static string[] Refused(Outcome<IrDocument> run) =>
        [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2107").Select(d => d.Message)];

    private static string Only(string sql, string schema) => Assert.Single(Refused(Run(sql, schema)));

    private const string Lines = """{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" } } } }""";

    private const string LinesOrText = """{ "type": ["array", "string"], "items": { "type": "object", "properties": { "sku": { "type": "string" } } } }""";

    private const string PlaceLines = "CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT sku, qty FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty');";

    // ---- what is warned of ------------------------------------------------------------------------------------------

    [Fact]
    public void A_key_read_strict_and_left_optional_and_a_value_a_column_can_t_convert_are_each_warned_of_with_a_value_and_remedies()
    {
        var run = Run(PlaceLines, Lines);

        Assert.Equal(
            [
                "dbo.p's @p is declared to allow [{}], which the procedure fails on: OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty') reads $[].sku strict, and the declaration leaves \"sku\" optional there. Add \"sku\" to \"required\" in the declaration, or make that read lax if the procedure can do without it.",
                "dbo.p's @p is declared to allow [{\"sku\":\"\",\"qty\":true}], which the procedure fails on: OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty') converts $[].qty to int, which fails on a boolean, a string that doesn't convert to int, a number with a fraction and a number written with an exponent, and the declaration allows them there. Declare $[].qty as \"integer\" with \"minimum\": -2147483648 and \"maximum\": 2147483647, or read it as a string type and convert it with TRY_CONVERT.",
            ],
            Refused(run));
        Assert.All(run.Diagnostics.Where(d => d.Code.ToString() == "HAR2107"), d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
    }

    /// <summary>
    /// Nothing of what the other reads fail on is lost by a column at <c>'$'</c>, in the procedure or in one it calls, and one that takes every
    /// element the declaration allows adds nothing.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("CREATE PROCEDURE dbo.p @p nvarchar(max) AS EXEC dbo.q @p;\nGO\n")]
    public void A_column_at_the_element_itself_leaves_the_other_reads_warnings_as_they_are(string caller)
    {
        const string Schema = """{ "type": "object", "properties": { "n": { "type": "string" }, "t": { "type": "string" }, "d": { "type": "number" }, "ids": { "type": "array", "items": { "type": ["integer", "null"] } } }, "required": ["n", "d", "ids"] }""";
        string[] Warned(string ids) =>
            [.. Run(caller + $"CREATE PROCEDURE dbo.{(caller.Length > 0 ? "q" : "p")} @p nvarchar(max) AS SELECT n, t, d FROM OPENJSON(@p) WITH (n int '$.n', t varchar(3) 'strict $.t', d decimal(5,2) '$.d'); {ids}", Schema)
                .Diagnostics.Where(d => d.Code.ToString() is "HAR2107" or "HAR2108").Select(d => $"{d.Code} {d.Message}")];

        var without = Warned("SELECT value FROM OPENJSON(@p, '$.ids');");

        Assert.Contains(without, w => w.StartsWith("HAR2107", StringComparison.Ordinal));
        Assert.Contains(without, w => w.StartsWith("HAR2108", StringComparison.Ordinal));
        Assert.Equal(without, Warned("SELECT id FROM OPENJSON(@p, '$.ids') WITH (id varchar(9) '$');"));

        // A null element of a string parameter's JSON is a row of NULL under strict too (observed), so nothing is said of it.
        Assert.Equal(without, Warned("SELECT id FROM OPENJSON(@p, '$.ids') WITH (id varchar(9) 'strict $');"));
    }

    /// <summary>An item a column at <c>'$'</c> fails on is warned of as a key's value is: observed in <c>An_element_read_itself_and_by_a_key_is_a_plain_value_or_the_object</c>.</summary>
    [Theory]
    [InlineData("int '$'", """{ "type": "string" }""", "[\"x\"]")]
    [InlineData("int '$'", """{ "type": "boolean" }""", "[true]")]
    [InlineData("nvarchar(9) 'strict $'", """{ "type": "object" }""", "[{}]")]
    [InlineData("nvarchar(9) '$'", """{ "type": ["string", "object"] }""", null)]
    [InlineData("int '$'", """{ "type": "boolean" }""", null, "json")]
    [InlineData("int '$'", """{ "type": "number" }""", null, "json")]
    [InlineData("bit '$'", """{ "type": "number" }""", null, "json")]
    [InlineData("int '$'", """{ "type": "string" }""", "[\"x\"]", "json")]
    [InlineData("bigint '$'", """{ "type": "boolean" }""", "[true]", "json")]
    [InlineData("bigint '$'", """{ "type": "number" }""", "[0.5]", "json")]
    [InlineData("varbinary(9) 'strict $'", """{ "type": ["object", "number"] }""", null, "json")]
    public void An_item_a_column_at_the_element_itself_fails_on_is_warned_of(string column, string items, string? witness, string type = "nvarchar(max)")
    {
        var warned = Refused(Run($"CREATE PROCEDURE dbo.p @p {type} AS SELECT c FROM OPENJSON(@p) WITH (c {column});", $$"""{ "type": "array", "items": {{items}} }"""));

        if (witness is null)
            Assert.Empty(warned);
        else
            Assert.StartsWith($"dbo.p's @p is declared to allow {witness}, which the procedure fails on", Assert.Single(warned), StringComparison.Ordinal);
    }

    /// <summary>A number a column at <c>'$'</c> changes is warned of as a key's value is.</summary>
    [Fact]
    public void An_item_a_column_at_the_element_itself_changes_is_warned_of()
    {
        var run = Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c decimal(5,2) '$');", """{ "type": "array", "items": { "type": "number" } }""");

        Assert.Contains("is declared to allow [1.005], which the procedure changes", Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2108").Message, StringComparison.Ordinal);
    }

    /// <summary>Which reads of the elements themselves fail on a null one: observed in <c>A_null_element_read_itself_fails_only_as_json_of_a_json_parameter</c>.</summary>
    [Theory]
    [InlineData("nvarchar(max) 'strict $' AS JSON", true)]
    [InlineData("json 'strict $'", true)]
    [InlineData("json 'strict $' AS JSON", true)]
    [InlineData("nvarchar(max) '$' AS JSON", false)]
    [InlineData("int 'strict $'", false)]
    [InlineData("nvarchar(max) 'strict $'", false)]
    public void A_null_element_read_itself_is_warned_of_only_as_json_of_a_json_parameter(string column, bool fails)
    {
        const string Schema = """{ "type": "array", "items": { "type": ["object", "null"] } }""";
        string Read(string name, string type) => $"CREATE PROCEDURE dbo.{name} @p {type} AS SELECT c FROM OPENJSON(@p) WITH (c {column});";

        // An object fails a strict column of another type (observed), which is another warning.
        int Nulls(string sql) => Refused(Run(sql, Schema)).Count(w => w.StartsWith("dbo.p's @p is declared to allow [null], which the procedure fails on", StringComparison.Ordinal));

        Assert.Equal(0, Nulls(Read("p", "nvarchar(max)")));
        Assert.Equal(fails ? 1 : 0, Nulls(Read("p", "json")));

        // A string passed to a procedure's json parameter is read as json there.
        Assert.Equal(fails ? 1 : 0, Nulls("CREATE PROCEDURE dbo.p @p nvarchar(max) AS EXEC dbo.q @p;\nGO\n" + Read("q", "json")));
    }

    [Fact]
    public void The_declaration_still_wins_where_it_is_warned_of()
    {
        // The key stays optional in what a caller is checked against: the warning says the declaration is wrong, never mends it.
        var doc = Run(PlaceLines, Lines).Expected();

        var parameter = Assert.Single(Object(doc, "dbo.p").Parameters);
        var items = Assert.IsType<IrArray>(parameter.Content).Items;
        Assert.Equal(IrPresence.Optional, Assert.Single(Fields(doc, items), f => f.Name == "sku").Presence);
        Assert.Null(parameter.InferredContent);
    }

    [Fact]
    public void A_strict_json_value_a_set_assigns_is_certain_to_run() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {}, which the procedure fails on: JSON_VALUE(@p, 'strict $.depot') reads $.depot strict",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS DECLARE @d nvarchar(20); SET @d = JSON_VALUE(@p, 'strict $.depot'); SELECT @d AS d;", """{ "type": "object", "properties": { "depot": { "type": "string" } } }"""));

    [Fact]
    public void An_object_where_a_strict_scalar_column_reads_is_warned_of() =>
        // The second warning: the first is 1e-7, a number written with an exponent, which decimal(9,3) refuses too.
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"w\":{}}, which the procedure fails on: OPENJSON(@p) WITH (w decimal(9,3) 'strict $.w') reads $.w strict, which fails on an object",
            Refused(Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT w FROM OPENJSON(@p) WITH (w decimal(9,3) 'strict $.w');", """{ "type": "object", "properties": { "w": { "type": ["number", "object"] } }, "required": ["w"] }"""))[1]);

    [Fact]
    public void Null_at_a_strict_row_path_is_warned_of() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"s\":null}, which the procedure fails on: OPENJSON(@p, 'strict $.s') WITH (c char(3) '$.c') reads $.s strict, which fails on null",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p, 'strict $.s') WITH (c char(3) '$.c');", """{ "type": "object", "properties": { "s": { "type": ["array", "null"] } }, "required": ["s"] }"""));

    [Fact]
    public void A_scalar_at_a_strict_json_query_is_warned_of() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"t\":true}, which the procedure fails on: JSON_QUERY(@p, 'strict $.t') reads $.t strict, which fails on a boolean, a number and a string",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS DECLARE @t nvarchar(max) = JSON_QUERY(@p, 'strict $.t'); SELECT @t AS t;", """{ "type": "object", "properties": { "t": {} }, "required": ["t"] }"""));

    [Fact]
    public void An_array_at_the_top_where_a_strict_path_starts_with_a_key_is_warned_of() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow [], which the procedure fails on: JSON_VALUE(@p, 'strict $.d') reads $ strict, which fails on an array",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS DECLARE @d nvarchar(20) = JSON_VALUE(@p, 'strict $.d'); SELECT @d AS d;", """{ "type": ["object", "array"], "properties": { "d": { "type": "string" } }, "required": ["d"] }"""));

    [Fact]
    public void A_scalar_at_the_top_is_warned_of_at_any_read() =>
        Assert.Equal(
            "dbo.p's @p is declared to allow \"x\", which the procedure fails on: JSON_VALUE(@p, '$.r') fails on any value that isn't an object or an array (13609), and the declaration allows a string at its top. Declare an object or an array there.",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT JSON_VALUE(@p, '$.r') AS r;", """{ "type": ["object", "string"] }"""));

    [Theory]
    [InlineData("uniqueidentifier", """["string", "number"]""", "{\"c\":1}", "a number and a string that doesn't convert to uniqueidentifier", "a string of \"format\": \"uuid\"")]
    [InlineData("date", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to date", "a string of \"format\": \"date\", from 0001-01-01 on")]
    [InlineData("datetime", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to datetime", "a string of \"format\": \"date\", from 1753-01-01 on")]
    [InlineData("smalldatetime", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to smalldatetime", "a string of \"format\": \"date\", from 1900-01-01 to 2079-06-06")]
    [InlineData("time", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to time", "a string of \"format\": \"time\", with an upper-case Z, an offset within ±14:00, no leap second and at most nine fractional digits")]
    [InlineData("real", "[\"number\", \"boolean\"]", "{\"c\":true}", "a boolean", "\"number\" with \"minimum\": -3.4028235e38 and \"maximum\": 3.4028235e38")]
    [InlineData("float", "[\"number\", \"boolean\"]", "{\"c\":true}", "a boolean", "\"number\" with \"minimum\": -1.7976931348623157e308 and \"maximum\": 1.7976931348623157e308")]
    [InlineData("bit", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to bit", "\"boolean\"")]
    [InlineData("bit", "\"number\"", "{\"c\":0.5}", "a number with a fraction and a number written with an exponent", "\"boolean\"")]
    [InlineData("decimal(9,2)", """["number", "boolean"]""", "{\"c\":true}", "a boolean and a number written with an exponent", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 9999999.99}, {\"type\": \"number\", \"minimum\": -9999999.99, \"maximum\": -1e-6}]")]
    [InlineData("int", "\"number\"", "{\"c\":0.5}", "a number with a fraction and a number written with an exponent", "\"integer\" with \"minimum\": -2147483648 and \"maximum\": 2147483647")]
    [InlineData("tinyint", "\"number\"", "{\"c\":0.5}", "a number with a fraction and a number written with an exponent", "\"integer\" with \"minimum\": 0 and \"maximum\": 255")]
    [InlineData("smallmoney", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to smallmoney", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 214748.3647}, {\"type\": \"number\", \"minimum\": -214748.3648, \"maximum\": -1e-6}]")]
    public void A_value_a_with_column_can_t_convert_is_warned_of(string column, string type, string witness, string fails, string suggestion) =>
        Assert.Equal(
            $"dbo.p's @p is declared to allow {witness}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on {fails}, and the declaration allows them there. Declare $.c as {suggestion}, or read it as a string type and convert it with TRY_CONVERT.",
            Only($"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c {column} '$.c');", $$"""{ "type": "object", "properties": { "c": { "type": {{type}} } } }"""));

    /// <summary>
    /// A vector column fails on every value but an array of its dimensions and a string that holds one. Beside it, a key that must be there is filled with
    /// such an array, so that the value named fails where the message says and nowhere else.
    /// </summary>
    [Theory]
    [InlineData("vector(2)", """{ "type": "array", "items": { "type": "number" } }""", "{\"c\":[]}", "an array that doesn't hold 2 numbers", 2)]
    [InlineData("vector(2)", """{ "type": "array", "items": { "type": "number" }, "minItems": 1 }""", "{\"c\":[0]}", "an array that doesn't hold 2 numbers", 2)]
    [InlineData("vector(1)", """{ "type": "array", "items": { "type": "number" }, "minItems": 1 }""", "{\"c\":[0,0]}", "an array that doesn't hold 1 number", 1)]
    [InlineData("vector(2)", """{ "type": "array", "items": { "type": "number" }, "minItems": 3, "maxItems": 3 }""", "{\"c\":[0,0,0]}", "an array that doesn't hold 2 numbers", 2)]
    [InlineData("vector(3)", """{ "type": "array", "items": { "type": "number" }, "minItems": 2, "maxItems": 2 }""", "{\"c\":[0,0]}", "an array that doesn't hold 3 numbers", 3)]
    [InlineData("vector(2)", """{ "type": "array", "items": { "type": "number" }, "minItems": 2, "maxItems": 3 }""", "{\"c\":[0,0,0]}", "an array that doesn't hold 2 numbers", 2)]
    [InlineData("vector(2)", """{ "type": "array", "items": { "type": "number", "enum": [1, 2] }, "minItems": 3 }""", "{\"c\":[1,1,1]}", "an array that doesn't hold 2 numbers", 2)]
    [InlineData("vector(5)", """{ "type": "array", "items": { "type": ["number", "null"] }, "minItems": 5 }""", "{\"c\":[0,0,0,0,0,0]}", "an array that doesn't hold 5 numbers", 5)]
    [InlineData("vector(2)", """{ "type": ["string", "boolean", "number", "object"] }""", "{\"c\":true}", "a boolean, a number, an object and a string that doesn't convert to vector(2)", 2)]
    public void A_value_a_vector_column_can_t_convert_is_warned_of(string column, string schema, string witness, string fails, int n) =>
        Assert.Equal(
            $"dbo.p's @p is declared to allow {witness}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on {fails}, and the declaration allows them there. Declare $.c as \"array\" with \"items\": {{\"type\": \"number\"}}, \"minItems\": {n} and \"maxItems\": {n}, or read it as nvarchar(max) AS JSON and convert it with TRY_CONVERT.",
            Only($"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c {column} '$.c');", $$"""{ "type": "object", "properties": { "c": {{schema}} } }"""));

    [Theory]
    [InlineData("nvarchar(max)", """{ "type": "array", "items": { "type": "number" }, "minItems": 2, "maxItems": 2 }""", 2)]
    [InlineData("nvarchar(max)", """{ "type": "array", "items": { "type": "number", "enum": [0.123456789] }, "minItems": 5 }""", 5)]
    [InlineData("json", """{ "type": "array", "items": { "type": "number" } }""", 2)]
    public void A_vector_column_is_silent_of_an_array_it_takes_and_of_a_json_parameter(string parameter, string schema, int n) =>
        Assert.Empty(Refused(Run($"CREATE PROCEDURE dbo.p @p {parameter} AS SELECT c FROM OPENJSON(@p) WITH (c vector({n}) '$.c');", $$"""{ "type": "object", "properties": { "c": {{schema}} } }""")));

    /// <summary>Each of two keys is declared too long, so neither can be filled with a value the procedure takes, and each is still warned of.</summary>
    [Fact]
    public void Two_vector_columns_declared_too_long_are_each_warned_of()
    {
        var zeros = $"[{string.Join(',', Enumerable.Repeat('0', 12))}]";
        const string Declared = """{ "type": "array", "items": { "type": "number" }, "minItems": 12, "maxItems": 12 }""";
        var found = Refused(Run(
            "CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c, d FROM OPENJSON(@p) WITH (c vector(8) '$.c', d vector(8) '$.d');",
            $$"""{ "type": "object", "properties": { "c": {{Declared}}, "d": {{Declared}} }, "required": ["c", "d"] }""")).ToList();
        Assert.Collection(
            found,
            m => Assert.StartsWith($"dbo.p's @p is declared to allow {{\"d\":{zeros},\"c\":{zeros}}}, which the procedure fails on: OPENJSON(@p) WITH (c vector(8) '$.c', d vector(8) '$.d') converts $.c to vector(8)", m, StringComparison.Ordinal),
            m => Assert.StartsWith($"dbo.p's @p is declared to allow {{\"c\":{zeros},\"d\":{zeros}}}, which the procedure fails on: OPENJSON(@p) WITH (c vector(8) '$.c', d vector(8) '$.d') converts $.d to vector(8)", m, StringComparison.Ordinal));
    }

    [Fact]
    public void A_value_named_for_another_key_holds_an_array_the_vector_column_takes() =>
        // The declaration's own smallest array, [], would fail at c, not at d.
        Assert.Contains(
            Refused(Run(
                "CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c, d FROM OPENJSON(@p) WITH (c vector(2) '$.c', d int '$.d');",
                """{ "type": "object", "properties": { "c": { "type": "array", "items": { "type": "number" } }, "d": { "type": "boolean" } }, "required": ["c", "d"] }""")),
            m => m.StartsWith("dbo.p's @p is declared to allow {\"c\":[0,0],\"d\":true}, which the procedure fails on: ", StringComparison.Ordinal));

    [Fact]
    public void A_string_of_a_least_length_is_padded_with_a_letter_that_never_converts() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":\"xxx\"}, which the procedure fails on: OPENJSON(@p) WITH (c int '$.c') converts $.c to int",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');", """{ "type": "object", "properties": { "c": { "type": "string", "minLength": 3 } } }"""));

    [Fact]
    public void A_listed_string_the_column_can_t_convert_is_warned_of_as_the_schema_allows_it() =>
        // Not a free string: the schema itself is asked, and "x" is what it lists.
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":\"x\"}, which the procedure fails on:",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');", """{ "type": "object", "properties": { "c": { "enum": ["x", "1"] } } }"""));

    [Fact]
    public void A_strict_read_in_a_procedure_called_for_certain_is_warned_of_through_the_call() =>
        Assert.Equal(
            "dbo.p's @p is declared to allow [{}], which the procedure fails on: EXEC dbo.q @l = @p, which passes it to dbo.q, whose OPENJSON(@l) WITH (sku varchar(20) 'strict $.sku') reads $[].sku strict, and the declaration leaves \"sku\" optional there. Add \"sku\" to \"required\" in the declaration, or make that read lax if the procedure can do without it.",
            Only(
                """
                CREATE PROCEDURE dbo.q @l nvarchar(max) AS SELECT sku FROM OPENJSON(@l) WITH (sku varchar(20) 'strict $.sku');
                GO
                CREATE PROCEDURE dbo.p @p nvarchar(max) AS EXEC dbo.q @l = @p;
                """,
                Lines));

    [Fact]
    public void A_key_an_open_object_lacks_is_warned_of_where_a_strict_read_requires_it() =>
        // Open: the object may lack the key, as it may hold anything there.
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {}, which the procedure fails on: JSON_VALUE(@p, 'strict $.b') reads $.b strict, and the declaration leaves \"b\" optional there.",
            Refused(Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT JSON_VALUE(@p, 'strict $.b') AS b;", """{ "type": "object", "properties": { "a": { "type": "string" } } }"""))[0]);

    private const string Accented = """{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "sk\u016d": { "type": "string" } }, "required": ["sk\u016d"] } }""";

    [Fact]
    public void A_value_with_a_character_past_ascii_is_named_at_an_nvarchar_parameter() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow [{\"skŭ\":\"\"}], which the procedure fails on:",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');", Accented));

    // ---- what is left silent ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("IF @b = 1 SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');")]
    [InlineData("SELECT TOP (1) sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $[0].sku') AS sku WHERE @b = 1;")]
    [InlineData("RETURN; SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');")]
    [InlineData("IF JSON_VALUE(@p, '$[0].x') = 1 RETURN; SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');")]
    [InlineData("SET @p = N'[{\"sku\":\"a\"}]'; SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');")]
    public void A_read_not_certain_to_see_the_callers_value_is_silent(string body)
    {
        // Under a top that may be a string too, which every read that runs fails on (13609): only a read certain to run says so.
        Assert.Empty(Refused(Run($"CREATE PROCEDURE dbo.p @p nvarchar(max), @b bit AS {body}", Lines)));
        Assert.Empty(Refused(Run($"CREATE PROCEDURE dbo.p @p nvarchar(max), @b bit AS {body}", LinesOrText)));
    }

    [Theory]
    // Narrower than the reads: sku required, qty an integer within int's range (1e+21 is an integer, which int refuses), nothing else.
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "type": "integer", "minimum": -2147483648, "maximum": 2147483647 } }, "required": ["sku"], "additionalProperties": false } }""")]
    // Listed strings, none of which is certain to fail at int: haruspex doesn't model which strings convert.
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "enum": ["1", "2"] } }, "required": ["sku"] } }""")]
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "const": "1" } }, "required": ["sku"] } }""")]
    // A pattern the schema can't say "x" matches or not, and a format it can't check: can't say, so silent.
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "type": "string", "pattern": "^[0-9]+$" } }, "required": ["sku"] } }""")]
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "type": "string", "format": "email" } }, "required": ["sku"] } }""")]
    public void A_declaration_that_allows_no_value_the_reads_fail_on_or_can_t_say_is_silent(string schema) =>
        Assert.Empty(Refused(Run(PlaceLines, schema)));

    [Fact]
    public void An_open_object_with_keys_no_read_names_is_silent() =>
        // A key no read names is lost, never a failure.
        Assert.Empty(Refused(Run(
            "CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');",
            """{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" } }, "required": ["sku"] } }""")));

    [Fact]
    public void A_value_with_a_character_past_ascii_is_silent_at_a_varchar_parameter() =>
        // Its code page may turn ŭ into u by best fit, sent unescaped, so the value may reach the read as one it takes.
        Assert.Empty(Refused(Run("CREATE PROCEDURE dbo.p @p varchar(max) AS SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku');", Accented)));

    [Fact]
    public void A_value_longer_than_the_parameter_is_silent() =>
        // Cut short, it fails as text that isn't JSON, not at the read named.
        Assert.Empty(Refused(Run("CREATE PROCEDURE dbo.p @p nvarchar(12) AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');", """{ "type": "object", "properties": { "c": { "type": "string", "minLength": 20 } } }""")));

    [Fact]
    public void A_string_of_format_date_at_a_date_column_is_silent() =>
        Assert.Empty(Refused(Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT d FROM OPENJSON(@p) WITH (d date '$.d');", """{ "type": "object", "properties": { "d": { "type": "string", "format": "date" } } }""")));

    [Fact]
    public void A_key_a_closed_object_never_has_is_left_to_HAR2102()
    {
        var run = Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT JSON_VALUE(@p, 'strict $.hub') AS hub;", """{ "type": "object", "properties": { "depot": { "type": "string" } }, "additionalProperties": false }""");

        Assert.Empty(Refused(run));
        Assert.Contains(run.Diagnostics, d => d.Code.ToString() == "HAR2102");
    }

    [Fact]
    public void A_functions_parameter_is_silent() =>
        // A function's reads run only as its callers call it; 0183 leaves functions to a later slice.
        Assert.Empty(Refused(Run(
            "CREATE FUNCTION dbo.f(@p nvarchar(max)) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku')); END;",
            Lines,
            "dbo.f.@p")));

    // ---- a number past a column's range, or written with an exponent (6n-e) ----------------------------------------------

    private static string Column(string column) => $"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c {column} '$.c');";

    private static string Number(string c) => $$"""{ "type": "object", "properties": { "c": {{c}} } }""";

    /// <summary>What a decimal or money remedy declares: the numbers from <paramref name="least"/> to <paramref name="greatest"/> written without an exponent.</summary>
    private static string Exact(string least, string greatest) =>
        $$"""
        "anyOf": [{"const": 0}, {"type": "number", "minimum": 1e-6, "maximum": {{greatest}}}, {"type": "number", "minimum": {{least}}, "maximum": -1e-6}]
        """;

    [Theory]
    [InlineData("tinyint", "\"integer\"", "256", "\"integer\" with \"minimum\": 0 and \"maximum\": 255")]
    [InlineData("smallint", "\"integer\"", "32768", "\"integer\" with \"minimum\": -32768 and \"maximum\": 32767")]
    [InlineData("int", "\"integer\"", "2147483648", "\"integer\" with \"minimum\": -2147483648 and \"maximum\": 2147483647")]
    [InlineData("bigint", "\"integer\"", "9223372036854775808", "\"integer\" with \"minimum\": -9223372036854775808 and \"maximum\": 9223372036854775807")]
    [InlineData("decimal(5,2)", "\"number\"", "999.995", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 999.99}, {\"type\": \"number\", \"minimum\": -999.99, \"maximum\": -1e-6}]")]
    [InlineData("numeric(5,0)", "\"number\"", "99999.5", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 99999}, {\"type\": \"number\", \"minimum\": -99999, \"maximum\": -1e-6}]")]
    [InlineData("money", "\"number\"", "922337203685477.58075", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 922337203685477.5807}, {\"type\": \"number\", \"minimum\": -922337203685477.5808, \"maximum\": -1e-6}]")]
    [InlineData("smallmoney", "\"number\"", "214748.36475", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 214748.3647}, {\"type\": \"number\", \"minimum\": -214748.3648, \"maximum\": -1e-6}]")]
    public void A_number_past_the_columns_range_is_warned_of_where_the_session_makes_the_overflow_an_error(string column, string type, string witness, string suggestion)
    {
        var expected = $"dbo.p's @p is declared to allow {{\"c\":{witness}}}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on a number past {column}'s range and a number written with an exponent, and the declaration allows them there. Declare $.c as {suggestion}, or read it as a string type and convert it with TRY_CONVERT.";
        var schema = Number($$"""{ "type": {{type}} }""");
        Assert.Equal(expected, Assert.Single(Refused(Run(Column(column), schema, session: """{ "ansiWarnings": true }"""))));
        Assert.Equal(expected, Assert.Single(Refused(Run(Column(column), schema, session: """{ "arithAbort": true }"""))));
        Assert.Equal(expected, Assert.Single(Refused(Run(Column(column), schema, session: """{ "ansiWarnings": true, "arithAbort": false }"""))));
    }

    [Fact]
    public void A_number_past_reals_range_is_warned_of_where_the_session_makes_the_overflow_an_error() =>
        Assert.Equal(
            "dbo.p's @p is declared to allow {\"c\":3.4028236e38}, which the procedure fails on: OPENJSON(@p) WITH (c real '$.c') converts $.c to real, which fails on a number past real's range, and the declaration allows them there. Declare $.c as \"number\" with \"minimum\": -3.4028235e38 and \"maximum\": 3.4028235e38, or read it as a string type and convert it with TRY_CONVERT.",
            Assert.Single(Refused(Run(Column("real"), Number("""{ "type": "number" }"""), session: """{ "ansiWarnings": true }"""))));

    [Theory]
    // Every option off or not known: with both off the column gives NULL or the value it last read, and the call goes on.
    [InlineData(null)]
    [InlineData("""{ "ansiWarnings": false, "arithAbort": false }""")]
    [InlineData("""{ "concatNullYieldsNull": true }""")]
    public void A_number_past_the_columns_range_is_silent_unless_the_session_makes_the_overflow_an_error(string? session)
    {
        // Bounded within 1e21 on each side, so only the range is past: silent.
        Assert.Empty(Refused(Run(Column("tinyint"), Number("""{ "type": "integer", "minimum": -1000, "maximum": 1000 }"""), session: session)));
        // 0 or from a millionth, so no number written with an exponent: only 999.995 is past the range.
        Assert.Empty(Refused(Run(Column("decimal(5,2)"), Number("""{ "anyOf": [{ "const": 0 }, { "type": "number", "minimum": 1e-6, "maximum": 1000 }] }"""), session: session)));
        Assert.Empty(Refused(Run(Column("real"), Number("""{ "type": "number" }"""), session: session)));
    }

    [Theory]
    [InlineData("tinyint", "\"integer\"", "1e+21", "\"integer\" with \"minimum\": 0 and \"maximum\": 255")]
    [InlineData("bigint", "\"integer\"", "1e+21", "\"integer\" with \"minimum\": -9223372036854775808 and \"maximum\": 9223372036854775807")]
    [InlineData("bit", "\"integer\"", "1e+21", "\"boolean\"")]
    // 21 integer digits or more: the remedy's branches stop at the greatest double under 1e21, which JSON.stringify writes with an exponent too.
    [InlineData("decimal(38,10)", "\"number\"", "1e-7", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 999999999999999868928}, {\"type\": \"number\", \"minimum\": -999999999999999868928, \"maximum\": -1e-6}]")]
    [InlineData("money", "\"number\"", "1e-7", "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 922337203685477.5807}, {\"type\": \"number\", \"minimum\": -922337203685477.5808, \"maximum\": -1e-6}]")]
    public void A_number_written_with_an_exponent_is_warned_of_whatever_the_session(string column, string type, string witness, string suggestion) =>
        Assert.Equal(
            $"dbo.p's @p is declared to allow {{\"c\":{witness}}}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on a number written with an exponent, and the declaration allows them there. Declare $.c as {suggestion}, or read it as a string type and convert it with TRY_CONVERT.",
            Assert.Single(Refused(Run(Column(column), Number($$"""{ "type": {{type}} }""")))));

    [Fact]
    public void A_float_column_is_silent_as_no_number_a_double_holds_is_past_its_range() =>
        Assert.Empty(Refused(Run(Column("float"), Number("""{ "type": "number" }"""), session: """{ "ansiWarnings": true }""")));

    /// <summary>
    /// A bound past what a <c>decimal</c> holds is compared exactly: <c>maximum: 1e39</c> allows 3.4028236e38, past <c>real</c>'s range,
    /// so it is warned of, and <c>maximum: 3.4e38</c> refuses it. Before 6n-f the schema read numbers as decimals and said nothing.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "number", "maximum": 1e39 }""", true)]
    [InlineData("""{ "type": "number", "minimum": -3.4e38, "maximum": 3.4e38 }""", false)]
    public void A_number_past_reals_range_is_judged_by_a_bound_past_what_a_decimal_holds(string schema, bool warned)
    {
        var found = Refused(Run(Column("real"), Number(schema), session: """{ "ansiWarnings": true }"""));
        if (warned)
            Assert.StartsWith("dbo.p's @p is declared to allow {\"c\":3.4028236e38}, which the procedure fails on: OPENJSON(@p) WITH (c real '$.c') converts $.c to real, which fails on a number past real's range", Assert.Single(found));
        else
            Assert.Empty(found);
    }

    [Theory]
    // The schema is asked: a declared bound that refuses the nearest value past the range is silent, one that allows it warns.
    [InlineData("""{ "type": "integer", "minimum": 0, "maximum": 255 }""", null)]
    [InlineData("""{ "type": "integer", "minimum": 0, "exclusiveMaximum": 256 }""", null)]
    [InlineData("""{ "type": "integer", "minimum": 0, "exclusiveMaximum": 257 }""", "256")]
    [InlineData("""{ "type": "integer", "minimum": 0, "maximum": 1000 }""", "256")]
    [InlineData("""{ "type": "integer", "exclusiveMinimum": -1, "maximum": 255 }""", null)]
    [InlineData("""{ "type": "integer", "exclusiveMinimum": -2, "maximum": 255 }""", "-1")]
    // A step is checked exactly (since 6n-h): 256 is a multiple of 2, so it is warned of, and of 3 it isn't, nor is -1 at least 0.
    [InlineData("""{ "type": "integer", "minimum": 0, "maximum": 1000, "multipleOf": 2 }""", "256")]
    [InlineData("""{ "type": "integer", "minimum": 0, "maximum": 1000, "multipleOf": 3 }""", null)]
    public void A_declared_bound_decides_whether_a_number_past_the_range_is_allowed(string c, string? witness)
    {
        var found = Refused(Run(Column("tinyint"), Number(c), session: """{ "ansiWarnings": true }"""));
        if (witness is null)
            Assert.Empty(found);
        else
            Assert.StartsWith($"dbo.p's @p is declared to allow {{\"c\":{witness}}}, which the procedure fails on: OPENJSON(@p) WITH (c tinyint '$.c') converts $.c to tinyint, which fails on a number past tinyint's range, and", Assert.Single(found));
    }

    [Theory]
    // What a decimal or money warning says to declare, under a session that makes an overflow an error and under none.
    [InlineData("decimal(5,2)", "-999.99", "999.99")]
    [InlineData("numeric(5,0)", "-99999", "99999")]
    [InlineData("money", "-922337203685477.5808", "922337203685477.5807")]
    [InlineData("smallmoney", "-214748.3648", "214748.3647")]
    public void Each_exact_numeric_remedy_applied_is_silent(string column, string least, string greatest)
    {
        var c = "{ " + Exact(least, greatest) + " }";
        Assert.Empty(Refused(Run(Column(column), Number(c), session: """{ "ansiWarnings": true }""")));
        Assert.Empty(Refused(Run(Column(column), Number(c))));
    }

    [Theory]
    // What each other warning says to declare, under a session that makes an overflow an error.
    [InlineData("tinyint", """{ "type": "integer", "minimum": 0, "maximum": 255 }""")]
    [InlineData("bit", """{ "type": "boolean" }""")]
    [InlineData("real", """{ "type": "number", "minimum": -3.4028235e38, "maximum": 3.4028235e38 }""")]
    public void Each_range_remedy_applied_is_silent(string column, string c) =>
        Assert.Empty(Refused(Run(Column(column), Number(c), session: """{ "ansiWarnings": true }""")));

    // ---- what the body, its callees and a json parameter do to them (6n-e, review) -----------------------------------------

    private const string Bounded = """{ "type": "object", "properties": { "c": { "type": "integer", "minimum": -1000, "maximum": 1000 } } }""";

    [Theory]
    // Both set off in the body: the call runs whatever the callers set.
    [InlineData("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;", """{ "ansiWarnings": true, "arithAbort": true }""")]
    [InlineData("SET ANSI_WARNINGS, ARITHABORT OFF;", """{ "ansiWarnings": true }""")]
    // One set off, where only it is declared on: a caller with the other off runs.
    [InlineData("SET ANSI_WARNINGS OFF;", """{ "ansiWarnings": true }""")]
    [InlineData("SET ARITHABORT OFF;", """{ "arithAbort": true }""")]
    // Anywhere in the body: haruspex doesn't follow which statements run before the read.
    [InlineData("IF 1 = 0 SET ANSI_WARNINGS OFF;", """{ "ansiWarnings": true }""")]
    // ANSI_DEFAULTS sets ANSI_WARNINGS with it.
    [InlineData("SET ANSI_DEFAULTS OFF;", """{ "ansiWarnings": true }""")]
    [InlineData("SET ANSI_DEFAULTS OFF; SET ARITHABORT OFF;", """{ "ansiWarnings": true, "arithAbort": true }""")]
    public void A_number_past_the_range_is_silent_where_the_body_sets_the_option_that_makes_it_an_error_off(string set, string session) =>
        Assert.Empty(Refused(Run($"CREATE PROCEDURE dbo.p @p nvarchar(max) AS {set} SELECT c FROM OPENJSON(@p) WITH (c tinyint '$.c');", Bounded, session: session)));

    [Theory]
    // The other option is declared on and never set off, so the overflow is still an error.
    [InlineData("SET ANSI_WARNINGS OFF;", """{ "ansiWarnings": true, "arithAbort": true }""")]
    [InlineData("SET ARITHABORT OFF;", """{ "ansiWarnings": true }""")]
    [InlineData("SET ANSI_WARNINGS ON;", """{ "ansiWarnings": true }""")]
    // ANSI_DEFAULTS leaves ARITHABORT as it was.
    [InlineData("SET ANSI_DEFAULTS OFF;", """{ "arithAbort": true }""")]
    public void A_number_past_the_range_is_still_warned_of_where_an_option_declared_on_is_never_set_off(string set, string session) =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":256}, which the procedure fails on:",
            Assert.Single(Refused(Run($"CREATE PROCEDURE dbo.p @p nvarchar(max) AS {set} SELECT c FROM OPENJSON(@p) WITH (c tinyint '$.c');", Bounded, session: session))));

    [Fact]
    public void A_number_past_the_range_is_silent_where_a_callee_sets_the_options_off() =>
        Assert.Empty(Refused(Run(
            """
            CREATE PROCEDURE dbo.q @l nvarchar(max) AS SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT c FROM OPENJSON(@l) WITH (c tinyint '$.c');
            GO
            CREATE PROCEDURE dbo.p @p nvarchar(max) AS EXEC dbo.q @l = @p;
            """,
            Bounded,
            session: """{ "ansiWarnings": true, "arithAbort": true }""")));

    [Fact]
    public void A_number_written_with_an_exponent_is_still_warned_of_where_the_body_sets_the_options_off() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":1e+21}, which the procedure fails on: OPENJSON(@p) WITH (c tinyint '$.c') converts $.c to tinyint, which fails on a number written with an exponent,",
            Assert.Single(Refused(Run("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT c FROM OPENJSON(@p) WITH (c tinyint '$.c');", Number("""{ "type": "integer" }"""), session: """{ "ansiWarnings": true }"""))));

    [Theory]
    // The json type keeps a number written out: an exponent's number is an overflow at an integer type and converts at a decimal or money.
    [InlineData("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');", "\"integer\"")]
    [InlineData("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c decimal(9,3) '$.c');", "\"number\"")]
    [InlineData("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c money '$.c');", "\"number\"")]
    [InlineData("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c decimal(38,0) '$.c');", "\"integer\"")]
    [InlineData("CREATE PROCEDURE dbo.q @l json AS SELECT c FROM OPENJSON(@l) WITH (c decimal(9,3) '$.c');\nGO\nCREATE PROCEDURE dbo.p @p nvarchar(max) AS EXEC dbo.q @l = @p;", "\"number\"")]
    public void A_number_written_with_an_exponent_is_silent_where_a_json_parameter_takes_the_value(string sql, string type) =>
        Assert.Empty(Refused(Run(sql, Number($$"""{ "type": {{type}} }"""))));

    [Fact]
    public void A_number_written_with_an_exponent_is_still_warned_of_at_bit_through_a_json_parameter() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":1e+21}, which the procedure fails on:",
            Assert.Single(Refused(Run("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c bit '$.c');", Number("""{ "type": "integer" }""")))));

    [Fact]
    public void A_number_past_the_range_through_a_json_parameter_is_warned_of_under_the_session() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"c\":2147483648}, which the procedure fails on: OPENJSON(@p) WITH (c int '$.c') converts $.c to int, which fails on a number past int's range, and",
            Assert.Single(Refused(Run("CREATE PROCEDURE dbo.p @p json AS SELECT c FROM OPENJSON(@p) WITH (c int '$.c');", Number("""{ "type": "integer" }"""), session: """{ "ansiWarnings": true }"""))));

    [Theory]
    // A decimal of more than 21 integer digits holds 1e21, which JSON.stringify writes with an exponent, and the column refuses.
    [InlineData("decimal(22,0)")]
    [InlineData("decimal(38,0)")]
    [InlineData("decimal(38,16)")]
    public void A_number_of_1e21_is_warned_of_at_a_decimal_whose_range_holds_it(string column) =>
        Assert.StartsWith(
            $"dbo.p's @p is declared to allow {{\"c\":1e+21}}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on a number written with an exponent,",
            Assert.Single(Refused(Run(Column(column), Number("""{ "type": "number", "minimum": 1 }""")))));

    [Theory]
    // At 21 integer digits the greatest, 999999999999999999999, is 1e21 as a double, so a validator comparing doubles would take 1e21.
    [InlineData("decimal(21,0)")]
    [InlineData("decimal(25,4)")]
    [InlineData("decimal(22,0)")]
    [InlineData("decimal(38,0)")]
    public void The_remedy_at_a_decimal_of_21_integer_digits_or_more_stops_at_the_greatest_double_under_1e21(string column)
    {
        var bounds = "\"anyOf\": [{\"const\": 0}, {\"type\": \"number\", \"minimum\": 1e-6, \"maximum\": 999999999999999868928}, {\"type\": \"number\", \"minimum\": -999999999999999868928, \"maximum\": -1e-6}]";
        Assert.EndsWith($"Declare $.c as {bounds}, or read it as a string type and convert it with TRY_CONVERT.", Assert.Single(Refused(Run(Column(column), Number("""{ "type": "number" }""")))));
        Assert.Empty(Refused(Run(Column(column), Number("{ " + bounds + " }"), session: """{ "ansiWarnings": true }""")));
    }

    [Theory]
    // Only the least side allowed: the value is the nearest past it.
    [InlineData("int", "\"integer\"", "-2147483649")]
    [InlineData("decimal(5,2)", "\"number\"", "-999.995")]
    [InlineData("numeric(5,0)", "\"number\"", "-99999.5")]
    [InlineData("money", "\"number\"", "-922337203685477.58085")]
    [InlineData("smallmoney", "\"number\"", "-214748.36485")]
    public void A_number_past_the_least_end_is_warned_of_where_only_that_side_is_allowed(string column, string type, string witness) =>
        Assert.StartsWith(
            $"dbo.p's @p is declared to allow {{\"c\":{witness}}}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on a number past {column}'s range",
            Assert.Single(Refused(Run(Column(column), Number($$"""{ "type": {{type}}, "maximum": 0 }"""), session: """{ "ansiWarnings": true }"""))));

    // ---- the remedies -------------------------------------------------------------------------------------------------

    [Theory]
    // Missing and conversion: what the declaration is told to say.
    [InlineData(PlaceLines, """{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "type": "integer", "minimum": -2147483648, "maximum": 2147483647 } }, "required": ["sku"] } }""")]
    // Missing: the read made lax; conversion: read as a string and converted with TRY_CONVERT.
    [InlineData("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT sku, TRY_CONVERT(int, qty) AS qty FROM OPENJSON(@p) WITH (sku varchar(20) '$.sku', qty nvarchar(40) '$.qty');", Lines)]
    // A scalar at the top: an object declared there.
    [InlineData("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT JSON_VALUE(@p, '$.r') AS r;", """{ "type": "object" }""")]
    // A strict read's kind: narrowed, or the read made lax.
    [InlineData("CREATE PROCEDURE dbo.p @p nvarchar(max) AS DECLARE @t nvarchar(max) = JSON_QUERY(@p, 'strict $.t'); SELECT @t AS t;", """{ "type": "object", "properties": { "t": { "type": "array" } }, "required": ["t"] }""")]
    [InlineData("CREATE PROCEDURE dbo.p @p nvarchar(max) AS DECLARE @t nvarchar(max) = JSON_QUERY(@p, '$.t'); SELECT @t AS t;", """{ "type": "object", "properties": { "t": {} } }""")]
    public void Each_remedy_applied_is_silent(string sql, string schema) =>
        Assert.Empty(Refused(Run(sql, schema)));

    /// <summary>A declared key that may be null is warned of where a strict column of a <c>json</c> parameter fails on it, and not from a string, which gives NULL.</summary>
    [Fact]
    public void A_null_a_strict_column_fails_on_is_warned_of_only_for_a_json_parameter()
    {
        const string Declared = """{ "type": "object", "properties": { "c": { "type": ["integer", "null"], "minimum": 0, "maximum": 9 } }, "required": ["c"] }""";
        const string Body = "AS SELECT c FROM OPENJSON(@p) WITH (c int 'strict $.c');";
        Assert.StartsWith("dbo.p's @p is declared to allow {\"c\":null}, which the procedure fails on:", Assert.Single(Refused(Run($"CREATE PROCEDURE dbo.p @p json {Body}", Declared))));
        Assert.Empty(Refused(Run($"CREATE PROCEDURE dbo.p @p nvarchar(max) {Body}", Declared)));
    }
}
