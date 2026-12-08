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
    /// <paramref name="schema"/> in the config file.
    /// </summary>
    private static Outcome<IrDocument> Run(string sql, string schema, string parameter = "dbo.p.@p")
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", sql);
        dir.File("schemas/p.schema.json", schema);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.DoesNotContain(project.Diagnostics, d => d.IsError);
        var config = $$"""{ "parameters": { "{{parameter}}": { "jsonSchema": "schemas/p.schema.json" } } }""";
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
                "dbo.p's @p is declared to allow [{\"sku\":\"\",\"qty\":true}], which the procedure fails on: OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty') converts $[].qty to int, which fails on a boolean, a string that doesn't convert to int and a number with a fraction, and the declaration allows them there. Declare $[].qty as \"integer\" with \"minimum\": -2147483648 and \"maximum\": 2147483647, or read it as a string type and convert it with TRY_CONVERT.",
            ],
            Refused(run));
        Assert.All(run.Diagnostics.Where(d => d.Code.ToString() == "HAR2107"), d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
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
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"w\":{}}, which the procedure fails on: OPENJSON(@p) WITH (w decimal(9,3) 'strict $.w') reads $.w strict, which fails on an object",
            Only("CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT w FROM OPENJSON(@p) WITH (w decimal(9,3) 'strict $.w');", """{ "type": "object", "properties": { "w": { "type": ["number", "object"] } }, "required": ["w"] }"""));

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
    [InlineData("decimal(9,2)", """["number", "boolean"]""", "{\"c\":true}", "a boolean", "\"number\" with \"minimum\": -9999999.99 and \"maximum\": 9999999.99")]
    [InlineData("int", "\"number\"", "{\"c\":0.5}", "a number with a fraction", "\"integer\" with \"minimum\": -2147483648 and \"maximum\": 2147483647")]
    [InlineData("tinyint", "\"number\"", "{\"c\":0.5}", "a number with a fraction", "\"integer\" with \"minimum\": 0 and \"maximum\": 255")]
    [InlineData("smallmoney", "\"string\"", "{\"c\":\"x\"}", "a string that doesn't convert to smallmoney", "\"number\" with \"minimum\": -214748.3648 and \"maximum\": 214748.3647")]
    public void A_value_a_with_column_can_t_convert_is_warned_of(string column, string type, string witness, string fails, string suggestion) =>
        Assert.Equal(
            $"dbo.p's @p is declared to allow {witness}, which the procedure fails on: OPENJSON(@p) WITH (c {column} '$.c') converts $.c to {column}, which fails on {fails}, and the declaration allows them there. Declare $.c as {suggestion}, or read it as a string type and convert it with TRY_CONVERT.",
            Only($"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT c FROM OPENJSON(@p) WITH (c {column} '$.c');", $$"""{ "type": "object", "properties": { "c": { "type": {{type}} } } }"""));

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
    // Narrower than the reads: sku required, qty an integer, nothing else.
    [InlineData("""{ "type": "array", "items": { "type": "object", "properties": { "sku": { "type": "string" }, "qty": { "type": "integer" } }, "required": ["sku"], "additionalProperties": false } }""")]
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
}
