using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A parameter's JSON content, judged under <see cref="IrFitOptions.Content"/>: what the application built against the baseline
/// may send there, its content, against what the procedure now takes, the candidate's. A refusal has a witness the baseline
/// admits and the candidate refuses, quoted whole; a key no longer read, and what can't be decided, are set aside
/// (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md). <c>BaselineFitTests.Content</c>, in the differential
/// tests, sends each witness to both procedures.
/// </summary>
public partial class IrFitTests
{
    private const string Item = "CREATE TABLE crate.item (sku varchar(20) NOT NULL PRIMARY KEY);";

    /// <summary>Rows read by <c>OPENJSON … WITH</c> into a table, certain to run, as an order's lines are.</summary>
    private const string PlaceLines = """
        CREATE PROCEDURE crate.place_lines @lines nvarchar(max) AS
        SET NOCOUNT ON;
        DECLARE @kept TABLE (sku varchar(20) NULL, qty smallint NULL, packing nvarchar(max) NULL);
        INSERT @kept (sku, qty, packing)
        SELECT sku, qty, packing FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', qty smallint '$.qty', packing nvarchar(max) '$.packing' AS JSON);
        SELECT sku, qty, packing FROM @kept;
        """;

    private static IrDocument Crate(string procedure) => InferProcedure.Infer("crate.*", ("tables.sql", Item), ("procedures.sql", procedure));

    /// <summary>Each content finding as <c>refused: … | why</c>, everything else left out.</summary>
    private static List<string> Content(IrDocument application, IrDocument database, bool inferred = true) =>
        [.. IrFit.Of(application, database, new IrFitOptions { Content = true, BaselineInferred = inferred })
            .Where(f => f.Change.Path.Contains("<json>", StringComparison.Ordinal))
            .Select(f => $"{f} | {f.Why}")];

    [Fact]
    public void A_key_a_strict_read_now_requires_is_refused_with_a_value_that_leaves_it_out()
    {
        var strict = Edit(PlaceLines, "'$.sku'", "'strict $.sku'");

        Assert.Equal(
            [
                "refused: crate.place_lines parameters[\"@lines\"]<json>.sku: presence changed from optional to always | the application may send {\"qty\":0}, which the procedure now fails on: a strict read certain to run requires the key",
                "refused: crate.place_lines parameters[\"@lines\"]<json>[]: became non-null | the application may send [null], which the procedure now fails on or loses",
                "refused: crate.place_lines parameters[\"@lines\"]<json>[].sku: presence changed from optional to always | the application may send [{}], which the procedure now fails on: a strict read certain to run requires the key",
            ],
            Content(Crate(PlaceLines), Crate(strict)));
    }

    [Fact]
    public void A_key_no_longer_required_fits()
    {
        var strict = Edit(PlaceLines, "'$.sku'", "'strict $.sku'");

        Assert.Empty(Content(Crate(strict), Crate(PlaceLines)));
        Assert.Empty(Content(Crate(PlaceLines), Crate(PlaceLines)));
    }

    [Fact]
    public void Content_is_judged_only_when_asked()
    {
        var strict = Edit(PlaceLines, "'$.sku'", "'strict $.sku'");

        Assert.Empty(IrFit.Of(Crate(PlaceLines), Crate(strict), new IrFitOptions()));
    }

    [Fact]
    public void A_shorter_column_a_narrower_integer_and_fewer_digits_are_each_refused_as_lost_or_failed()
    {
        Assert.Contains(
            "refused: crate.place_lines parameters[\"@lines\"]<json>.sku: length changed from at most 20 to at most 10 | the application may send {\"sku\":\"xxxxxxxxxxx\"}, which the procedure now fails on or loses",
            Content(Crate(PlaceLines), Crate(Edit(PlaceLines, "sku varchar(20) '", "sku varchar(10) '"))));
        Assert.Contains(
            "refused: crate.place_lines parameters[\"@lines\"]<json>.qty: upper bound changed from at most 32767 to at most 255 | the application may send {\"qty\":256}, which the procedure now fails on or loses",
            Content(Crate(PlaceLines), Crate(Edit(PlaceLines, "qty smallint '", "qty tinyint '"))));

        var weighed = Edit(PlaceLines, "qty smallint '", "qty decimal(9, 2) '");
        Assert.Contains(
            "refused: crate.place_lines parameters[\"@lines\"]<json>.qty: digits changed from precision 9, scale 2 to precision 9, scale 1 | the application may send {\"qty\":0.01}, which the procedure now fails on or loses",
            Content(Crate(weighed), Crate(Edit(weighed, "decimal(9, 2) '", "decimal(9, 1) '"))));
    }

    [Fact]
    public void A_kind_no_read_keeps_at_an_optional_key_is_refused()
    {
        const string Options = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS DECLARE @limits nvarchar(max) = JSON_QUERY(@options, '$.limits'); SELECT @limits AS limits;";

        Assert.Equal(
            [
                "refused: crate.set_mode parameters[\"@options\"]<json>.limits: type changed from any JSON object to one of string, number, boolean | the application may send {\"limits\":{}}, which the procedure now fails on or loses",
                "refused: crate.set_mode parameters[\"@options\"]<json>.limits: type changed from any JSON array to one of string, number, boolean | the application may send {\"limits\":[]}, which the procedure now fails on or loses",
            ],
            Content(Crate(Options), Crate(Edit(Options, "JSON_QUERY", "JSON_VALUE"))));
    }

    [Fact]
    public void A_key_no_longer_read_is_set_aside_not_refused()
    {
        var unread = Edit(PlaceLines, ", packing nvarchar(max) '$.packing' AS JSON", "");
        unread = Edit(unread, "SELECT sku, qty, packing FROM OPENJSON", "SELECT sku, qty, NULL FROM OPENJSON");

        Assert.Equal(
            [
                "ignored: crate.place_lines parameters[\"@lines\"]<json>.packing: removed (any JSON object or array, nullable) | the application may send {\"packing\":{}}, and the procedure no longer reads the key, which it sets aside",
                "ignored: crate.place_lines parameters[\"@lines\"]<json>[].packing: removed (any JSON object or array, nullable) | the application may send [{\"packing\":{}}], and the procedure no longer reads the key, which it sets aside",
            ],
            Content(Crate(PlaceLines), Crate(unread)));
    }

    [Fact]
    public void A_parameter_the_baseline_does_not_read_as_json_is_any_text_and_a_strict_read_now_refuses_it()
    {
        const string Kept = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS SELECT @options AS options;";
        const string Read = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS DECLARE @mode nvarchar(10) = JSON_VALUE(@options, 'strict $.mode'); SELECT @mode AS mode;";

        var findings = Content(Crate(Kept), Crate(Read));

        Assert.Contains(
            "refused: crate.set_mode parameters[\"@options\"]<json>.mode: added (one of string, number, boolean, nullable) | the application may send {}, which the procedure now fails on: a strict read certain to run requires the key",
            findings);
        Assert.Contains(
            "refused: crate.set_mode parameters[\"@options\"]<json>: type changed from any JSON array to the object SetModeOptions | the application may send [], which the procedure now fails on or loses",
            findings);
        Assert.Contains(
            "refused: crate.set_mode parameters[\"@options\"]<json>: type changed from string to the object SetModeOptions | the application may send \"x\", which the procedure now fails on or loses",
            findings);
    }

    /// <summary>
    /// In an IR baseline a string parameter doesn't say whether its procedure reads it as JSON: <c>generate --baseline</c> leaves
    /// one a string where the two databases read it otherwise, and an IR written before inference holds no content. So it is
    /// undecided, not judged as any JSON, which would refuse the very procedure it was combined from.
    /// </summary>
    [Fact]
    public void A_string_parameter_of_an_ir_baseline_is_undecided_against_content()
    {
        const string Kept = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS SELECT @options AS options;";
        const string Read = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS DECLARE @mode nvarchar(10) = JSON_VALUE(@options, 'strict $.mode'); SELECT @mode AS mode;";

        Assert.Equal(
            ["ignored: crate.set_mode parameters[\"@options\"]<json>: can't be shown either way to take what was sent | the baseline is an IR file, where a string parameter doesn't say whether its procedure reads it as JSON (a combined document leaves it a string where the two databases read it otherwise), so what the application may send isn't known"],
            Content(Crate(Kept), Crate(Read), inferred: false));
    }

    [Fact]
    public void Content_the_baseline_does_not_infer_is_undecided_as_is_content_the_candidate_no_longer_infers()
    {
        const string Guarded = "CREATE PROCEDURE crate.check_manifest @manifest nvarchar(max) AS IF ISJSON(@manifest) = 0 RETURN; SELECT JSON_VALUE(@manifest, '$.ref') AS ref;";
        const string Unguarded = "CREATE PROCEDURE crate.check_manifest @manifest nvarchar(max) AS SELECT JSON_VALUE(@manifest, 'strict $.ref') AS ref;";

        Assert.Equal(
            ["ignored: crate.check_manifest parameters[\"@manifest\"]<json>: can't be shown either way to take what was sent | the baseline's procedure reads it in a way haruspex doesn't follow (isjson-test), so what the application may send isn't known"],
            Content(Crate(Guarded), Crate(Unguarded)));
        Assert.Equal(
            ["ignored: crate.check_manifest parameters[\"@manifest\"]<json>: can't be shown either way to take what was sent | the procedure now reads it in a way haruspex doesn't follow (isjson-test), so what it takes isn't known"],
            Content(Crate(Unguarded), Crate(Guarded)));
    }

    [Fact]
    public void A_candidate_that_no_longer_reads_the_parameter_as_json_takes_any_text()
    {
        const string Kept = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS SELECT @options AS options;";
        const string Read = "CREATE PROCEDURE crate.set_mode @options nvarchar(max) AS DECLARE @mode nvarchar(10) = JSON_VALUE(@options, 'strict $.mode'); SELECT @mode AS mode;";

        Assert.Empty(Content(Crate(Read), Crate(Kept)));
    }

    // ---- declared content ---------------------------------------------------------------------------------------------

    private const string Quote = "CREATE PROCEDURE crate.quote @options nvarchar(max) AS SELECT JSON_VALUE(@options, '$.speed') AS speed;";

    private const string Options = """
        { "type": "object", "properties": { "speed": { "enum": ["standard", "express"] }, "note": { "type": "string" } },
          "required": ["speed"], "additionalProperties": false }
        """;

    /// <summary><see cref="Quote"/>, which also hands <c>@options</c> back as a result, so the result shares its declared type.</summary>
    private const string QuoteBack = "CREATE PROCEDURE crate.quote @options nvarchar(max) AS SELECT JSON_VALUE(@options, '$.speed') AS speed; SELECT @options AS options;";

    /// <summary>The procedure <see cref="Quote"/>, or <paramref name="procedure"/>, with <c>@options</c> declared to hold <paramref name="schema"/>.</summary>
    private static IrDocument Quoted(string schema, string procedure = Quote)
    {
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Item);
        dir.File("db/procedures.sql", procedure);
        dir.File("schemas/options.schema.json", schema);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        const string Config = """{ "parameters": { "crate.quote.@options": { "jsonSchema": "schemas/options.schema.json" } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(Config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        return project.Infer(project.Procedures, read.Expected()).Expected();
    }

    [Fact]
    public void A_declaration_that_now_requires_a_key_or_narrows_a_value_is_refused_on_the_contract()
    {
        Assert.Equal(
            ["refused: crate.quote parameters[\"@options\"]<json>.note: presence changed from optional to always | the application may send {\"speed\":\"standard\"}, which the procedure's declared schema no longer allows"],
            Content(Quoted(Options), Quoted(Edit(Options, "\"required\": [\"speed\"]", "\"required\": [\"speed\", \"note\"]"))));
        Assert.Equal(
            ["refused: crate.quote parameters[\"@options\"]<json>.speed: value set grew: added \"express\" | the application may send {\"speed\":\"express\"}, which the procedure's declared schema no longer allows"],
            Content(Quoted(Options), Quoted(Edit(Options, "[\"standard\", \"express\"]", "[\"standard\"]"))));
    }

    /// <summary>
    /// A declared bound is part of the contract (0189): a candidate whose declaration narrows it is refused, with a witness the
    /// baseline's bounds allow; one that widens it fits.
    /// </summary>
    [Fact]
    public void A_declaration_that_narrows_a_bound_is_refused_with_a_witness_inside_the_baseline_s_and_one_that_widens_it_fits()
    {
        var bounded = Edit(Options, "\"note\": { \"type\": \"string\" }", "\"qty\": { \"type\": \"integer\", \"minimum\": 1, \"maximum\": 255 }");

        var narrower = Quoted(Edit(bounded, "\"maximum\": 255", "\"maximum\": 100"));
        Assert.Equal(
            ["refused: crate.quote parameters[\"@options\"]<json>.qty: upper bound changed from at most 255 to at most 100 | the application may send {\"speed\":\"standard\",\"qty\":101}, which the procedure's declared schema no longer allows"],
            Content(Quoted(bounded), narrower));

        // The witness is one the baseline's own bounds allow, even where they and the candidate's share no value.
        Assert.Equal(
            ["refused: crate.quote parameters[\"@options\"]<json>.qty: upper bound changed from at most 255 to at most 100 | the application may send {\"speed\":\"standard\",\"qty\":255}, which the procedure's declared schema no longer allows"],
            Content(Quoted(Edit(bounded, "\"minimum\": 1", "\"minimum\": 150")), narrower));
        Assert.Empty(Content(Quoted(bounded), Quoted(Edit(bounded, "\"maximum\": 255", "\"maximum\": 1000"))));
    }

    /// <summary>
    /// A declared integer is whole (0190): a candidate whose declaration makes a number an integer is refused, with a fraction the
    /// baseline's bounds allow; one that makes an integer a number fits, and so does one whose bounds leave no fraction to send.
    /// </summary>
    [Fact]
    public void A_declaration_that_makes_a_number_whole_is_refused_with_a_fraction_inside_the_baseline_s_bounds_and_one_that_widens_it_fits()
    {
        var number = Edit(Options, "\"note\": { \"type\": \"string\" }", "\"qty\": { \"type\": \"number\", \"minimum\": 3, \"maximum\": 255 }");
        var integer = Edit(number, "{ \"type\": \"number\", \"minimum\": 3", "{ \"type\": \"integer\", \"minimum\": 3");

        Assert.Equal(
            ["refused: crate.quote parameters[\"@options\"]<json>.qty: changed from any number to a whole number | the application may send {\"speed\":\"standard\",\"qty\":3.5}, which the procedure's declared schema no longer allows"],
            Content(Quoted(number), Quoted(integer)));
        Assert.Empty(Content(Quoted(integer), Quoted(number)));

        // Between 3 and 3, a number is the whole number 3.
        var three = Edit(number, "\"maximum\": 255", "\"maximum\": 3");
        Assert.DoesNotContain(Content(Quoted(three), Quoted(Edit(three, "{ \"type\": \"number\", \"minimum\": 3", "{ \"type\": \"integer\", \"minimum\": 3"))), f => f.StartsWith("refused", StringComparison.Ordinal));
    }

    /// <summary>
    /// A declared step is part of the contract (0194): a candidate whose declaration adds one, or changes it to one the baseline's
    /// numbers aren't all multiples of, is refused, with a witness the baseline's declaration allows and the candidate's refuses, each
    /// asked of the declaration's own check. One whose step divides the baseline's fits, as does one that drops it, or one whose
    /// bounds leave no number off the step to send.
    /// </summary>
    [Theory]
    [InlineData("\"type\": \"number\", \"minimum\": 3, \"maximum\": 255", "\"type\": \"number\", \"minimum\": 3, \"maximum\": 255, \"multipleOf\": 0.5", "any number", "a multiple of 0.5", "3.25")]
    [InlineData("\"type\": \"number\", \"minimum\": 0, \"maximum\": 100, \"multipleOf\": 0.01", "\"type\": \"number\", \"minimum\": 0, \"maximum\": 100, \"multipleOf\": 0.02", "a multiple of 0.01", "a multiple of 0.02", "0.01")]
    [InlineData("\"type\": \"integer\", \"minimum\": 1, \"maximum\": 10", "\"type\": \"integer\", \"minimum\": 1, \"maximum\": 10, \"multipleOf\": 3", "any number", "a multiple of 3", "1")]
    [InlineData("\"type\": \"number\", \"minimum\": 0.03, \"maximum\": 0.07, \"multipleOf\": 0.02", "\"type\": \"number\", \"minimum\": 0.03, \"maximum\": 0.07, \"multipleOf\": 0.04", "a multiple of 0.02", "a multiple of 0.04", "0.06")]
    public void A_declaration_that_adds_or_coarsens_a_step_is_refused_with_a_witness_the_baseline_allows(string baseline, string candidate, string before, string after, string witness)
    {
        var was = Edit(Options, "\"note\": { \"type\": \"string\" }", $"\"qty\": {{ {baseline} }}");
        var now = Edit(Options, "\"note\": { \"type\": \"string\" }", $"\"qty\": {{ {candidate} }}");
        var sent = $"{{\"speed\":\"standard\",\"qty\":{witness}}}";

        Assert.Equal(
            [$"refused: crate.quote parameters[\"@options\"]<json>.qty: changed from {before} to {after} | the application may send {sent}, which the procedure's declared schema no longer allows"],
            Content(Quoted(was), Quoted(now)));
        Assert.True(DeclarationOf(was).Allows(sent));
        Assert.False(DeclarationOf(now).Allows(sent));
    }

    [Fact]
    public void A_declaration_whose_step_divides_the_baseline_s_or_drops_it_fits_and_one_with_no_number_off_the_step_to_send_is_not_refused()
    {
        var cents = Edit(Options, "\"note\": { \"type\": \"string\" }", "\"qty\": { \"type\": \"number\", \"multipleOf\": 0.02 }");
        Assert.Empty(Content(Quoted(cents), Quoted(Edit(cents, "0.02", "0.01"))));
        Assert.Empty(Content(Quoted(cents), Quoted(Edit(cents, ", \"multipleOf\": 0.02", ""))));

        // Between 3 and 3, every whole number is a multiple of 3.
        var three = Edit(Options, "\"note\": { \"type\": \"string\" }", "\"qty\": { \"type\": \"integer\", \"minimum\": 3, \"maximum\": 3 }");
        Assert.DoesNotContain(Content(Quoted(three), Quoted(Edit(three, "\"maximum\": 3", "\"maximum\": 3, \"multipleOf\": 3"))), f => f.StartsWith("refused", StringComparison.Ordinal));
    }

    /// <summary>
    /// A result that shares a declared type has its step only as a note (0194): the application's schema takes any number there, so
    /// a candidate whose declaration drops the step is no break on the result, though the change is still reported.
    /// </summary>
    [Fact]
    public void A_step_dropped_from_a_type_a_result_shares_fits_and_is_reported_as_a_change()
    {
        var cents = Edit(Options, "\"note\": { \"type\": \"string\" }", "\"qty\": { \"type\": \"number\", \"multipleOf\": 0.01 }");
        var was = Quoted(cents, QuoteBack);
        var now = Quoted(Edit(cents, ", \"multipleOf\": 0.01", ""), QuoteBack);

        Assert.DoesNotContain(IrFit.Of(was, now, new IrFitOptions { Content = true, BaselineInferred = true }), f => f.Change.Kind == IrChangeKind.StepChanged);
        Assert.Contains(IrComparison.Compare(was, now), c => c.Kind == IrChangeKind.StepChanged && c.ToString().Contains("results[1]", StringComparison.Ordinal));
    }

    /// <summary><see cref="Quote"/>'s <c>@options</c> declared to hold <paramref name="schema"/>, as the config reads it, which judges a JSON text.</summary>
    private static ParameterDeclaration DeclarationOf(string schema)
    {
        using var dir = new TempDirectory();
        dir.File("schemas/options.schema.json", schema);
        const string Config = """{ "parameters": { "crate.quote.@options": { "jsonSchema": "schemas/options.schema.json" } } }""";
        return Assert.Single(ConfigReader.Read(Encoding.UTF8.GetBytes(Config), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected().Parameters);
    }

    [Fact]
    public void A_key_a_closed_declaration_drops_is_set_aside_and_one_an_open_declaration_drops_fits()
    {
        var dropped = Edit(Options, ", \"note\": { \"type\": \"string\" }", "");

        Assert.Equal(
            ["ignored: crate.quote parameters[\"@options\"]<json>.note: removed (string) | the application may send {\"speed\":\"standard\",\"note\":\"x\"}, and the procedure no longer reads the key, which it sets aside"],
            Content(Quoted(Options), Quoted(dropped)));
        Assert.Empty(Content(Quoted(Options), Quoted(Edit(dropped, "false", "true"))));
    }

    [Fact]
    public void An_open_declaration_may_send_any_value_at_a_key_it_does_not_list_so_a_key_the_candidate_types_is_refused()
    {
        var open = Edit(Edit(Options, ", \"note\": { \"type\": \"string\" }", ""), "false", "true");

        var findings = Content(Quoted(open), Quoted(Options));

        Assert.Contains(
            "refused: crate.quote parameters[\"@options\"]<json>.note: type changed from any JSON object to string | the application may send {\"speed\":\"standard\",\"note\":{}}, which the procedure's declared schema no longer allows",
            findings);
        Assert.Empty(Content(Quoted(Options), Quoted(open)));
    }

    [Fact]
    public void A_value_covered_only_by_several_variants_together_is_undecided_not_refused()
    {
        var split = Edit(Options, "\"speed\": { \"enum\": [\"standard\", \"express\"] }", "\"speed\": { \"anyOf\": [{ \"const\": \"standard\" }, { \"const\": \"express\" }] }");

        Assert.Equal(
            ["ignored: crate.quote parameters[\"@options\"]<json>.speed: can't be shown either way to take what was sent | it can't be shown either way that the procedure takes everything the application may send there"],
            Content(Quoted(Options), Quoted(split)));
    }

    /// <summary>
    /// A declared baseline against an inferred candidate: the declaration says what the application sends, not what the baseline's
    /// procedure took, and the IR keeps no inferred content beside it, so a value the candidate fails on isn't shown to run on the
    /// baseline. It is undecided, naming the value, not refused (0185's known gaps).
    /// </summary>
    [Fact]
    public void A_declared_baseline_meets_an_inferred_candidate_and_a_key_a_strict_read_requires_is_undecided()
    {
        const string Optional = """{ "type": "object", "properties": { "speed": { "type": "string", "maxLength": 20 } } }""";

        Assert.Equal(
            ["ignored: crate.quote parameters[\"@options\"]<json>.speed: can't be shown either way to take what was sent | the application may send {}, which the procedure now fails on or loses, but the baseline's content is declared, so it isn't shown that the baseline's procedure took it"],
            Content(Quoted(Optional), Crate(Edit(Quote, "'$.speed'", "'strict $.speed'"))));
    }

    /// <summary>
    /// A declared number or boolean that the procedure now reads as text shorter than it may be is cut without an error (1234567 at <c>varchar(3)</c> is 123), which
    /// the text beside it in the inferred content says. One that always fits the text is taken, as is any at a longer one.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "number" }""", "varchar(3)", 3)]
    [InlineData("""{ "type": "number" }""", "varchar(24)", 24)]
    [InlineData("""{ "type": "number" }""", "varchar(25)", null)]
    [InlineData("""{ "type": "integer", "minimum": -99, "maximum": 999 }""", "varchar(3)", null)]
    [InlineData("""{ "type": "integer", "minimum": -100, "maximum": 999 }""", "varchar(3)", 3)]
    [InlineData("""{ "type": "boolean" }""", "varchar(4)", 4)]
    [InlineData("""{ "type": "boolean" }""", "varchar(5)", null)]
    public void A_declared_number_or_boolean_the_procedure_now_reads_as_shorter_text_is_undecided(string declared, string type, int? limit)
    {
        var schema = $$"""{ "type": "object", "properties": { "speed": {{declared}} } }""";

        var findings = Content(Quoted(schema), Crate($"CREATE PROCEDURE crate.quote @options nvarchar(max) AS SELECT speed FROM OPENJSON(@options) WITH (speed {type} '$.speed');"));

        Assert.Equal(
            limit is null ? [] : [$"ignored: crate.quote parameters[\"@options\"]<json>.speed: can't be shown either way to take what was sent | the procedure now reads it as text of at most {limit}, which cuts a longer number or boolean without an error"],
            findings);
    }

    /// <summary>
    /// The same where the procedure also reads the key as another type: a declared number or boolean that either read keeps is taken, and one that neither
    /// does is undecided, as the generated schema refuses it.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "boolean" }""", "int", 3)]
    [InlineData("""{ "type": "boolean" }""", "bit", null)]
    [InlineData("""{ "type": "number" }""", "int", 3)]
    [InlineData("""{ "type": "number" }""", "float", null)]
    [InlineData("""{ "type": "integer", "minimum": -100000, "maximum": 100000 }""", "int", null)]
    [InlineData("""{ "type": "integer", "minimum": -100000, "maximum": 100000 }""", "smallint", 3)]
    [InlineData("""{ "type": "integer", "minimum": -100000, "maximum": 100000 }""", "uniqueidentifier", 3)]
    public void A_declared_number_or_boolean_the_procedure_now_reads_as_shorter_text_and_as_another_type_is_held_to_both(string declared, string other, int? limit)
    {
        var schema = $$"""{ "type": "object", "properties": { "speed": {{declared}} } }""";

        var findings = Content(Quoted(schema), Crate($"""
            CREATE PROCEDURE crate.quote @options nvarchar(max), @more bit = 0 AS
            SELECT speed FROM OPENJSON(@options) WITH (speed varchar(3) '$.speed');
            IF @more = 1 SELECT speed FROM OPENJSON(@options) WITH (speed {other} '$.speed');
            """));

        Assert.Equal(
            limit is null ? [] : [$"ignored: crate.quote parameters[\"@options\"]<json>.speed: can't be shown either way to take what was sent | the procedure now reads it as text of at most {limit}, which cuts a longer number or boolean without an error"],
            findings);
    }

    /// <summary>
    /// A strict read the baseline makes under <c>WHERE 1 = 1</c> isn't counted certain to run, so its key is optional, but marked
    /// as one a strict read may require, and a null row as one it may fail on: the baseline's procedure failed on a value without
    /// the key too (observed), so the candidate's requiring it is undecided, not refused, naming why.
    /// </summary>
    [Fact]
    public void A_key_a_strict_read_not_certain_to_run_requires_in_the_baseline_stays_undecided()
    {
        const string Filtered = "CREATE PROCEDURE crate.count_lines @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku') WHERE 1 = 1;";

        var findings = Content(Crate(Filtered), Crate(Edit(Filtered, " WHERE 1 = 1", "")));

        Assert.Contains(
            "ignored: crate.count_lines parameters[\"@lines\"]<json>[].sku: can't be shown either way to take what was sent | a strict read the baseline's procedure makes would require the key, where none is certain to run, so it isn't shown that it took a value without it",
            findings);
        Assert.Contains(
            "ignored: crate.count_lines parameters[\"@lines\"]<json>[]: can't be shown either way to take what was sent | a strict read the baseline's procedure makes would fail on a null item, where none is certain to run, so it isn't shown that it took one",
            findings);
        Assert.DoesNotContain(findings, f => f.StartsWith("refused:", StringComparison.Ordinal));
    }

    /// <summary>
    /// Null at a key the database now refuses it at, where the baseline reads the key strict and isn't certain to: undecided where that read may have failed on null
    /// too, as a <c>WITH</c> column of a <c>json</c> parameter does and any path through the key, and refused where it gave NULL, as a string's column does.
    /// </summary>
    [Theory]
    [InlineData("json", "json", "'strict $.sku'", "sku", true)]
    [InlineData("nvarchar(max)", "json", "'strict $.sku'", "sku", false)]
    [InlineData("nvarchar(max)", "nvarchar(max)", "'strict $.item.sku'", "item", true)]
    [InlineData("json", "json", "'$.sku'", "sku", false)]
    public void Null_at_a_key_is_undecided_only_where_the_baseline_s_strict_read_may_have_failed_on_it(string was, string now, string path, string key, bool undecided)
    {
        static string Lines(string type, string path, string filter) =>
            $"CREATE PROCEDURE crate.count_lines @lines {type} AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) {path}){filter};";

        var findings = Content(Crate(Lines(was, path, " WHERE 1 = 1")), Crate(Lines(now, path.Replace("'$", "'strict $", StringComparison.Ordinal), "")));

        var place = $"crate.count_lines parameters[\"@lines\"]<json>[].{key}: ";
        Assert.True(undecided == findings.Any(f => f.StartsWith($"ignored: {place}can't be shown either way", StringComparison.Ordinal)), string.Join("\n", findings));
        Assert.Equal(!undecided, findings.Any(f => f.StartsWith($"refused: {place}", StringComparison.Ordinal) && f.Contains(":null}", StringComparison.Ordinal)));
    }

    /// <summary>The same key read lax in the baseline: nothing marks it, so the strict read that is now certain is refused, as before.</summary>
    [Fact]
    public void A_key_read_lax_in_the_baseline_is_still_refused_where_a_strict_read_now_requires_it()
    {
        const string Lax = "CREATE PROCEDURE crate.count_lines @lines nvarchar(max) AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku');";

        Assert.Contains(
            "refused: crate.count_lines parameters[\"@lines\"]<json>[].sku: presence changed from optional to always | the application may send [{}], which the procedure now fails on: a strict read certain to run requires the key",
            Content(Crate(Lax), Crate(Edit(Lax, "'$.sku'", "'strict $.sku'"))));
    }

    /// <summary>
    /// A witness is text the application sends, so one longer than the parameter can't be sent and isn't named: at
    /// <c>nvarchar(8)</c> the object's only witness, <c>{"qty":0}</c>, is nine characters, while the array's still fit.
    /// </summary>
    [Fact]
    public void A_witness_longer_than_the_parameter_is_not_named()
    {
        var shortly = Edit(PlaceLines, "@lines nvarchar(max)", "@lines nvarchar(8)");

        var findings = Content(Crate(shortly), Crate(Edit(shortly, "'$.sku'", "'strict $.sku'")));

        Assert.DoesNotContain(findings, f => f.Contains("{\"qty\":0}", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Contains("may send [{}]", StringComparison.Ordinal));
    }

    /// <summary>
    /// A key's name may be outside ASCII, and so may a witness that holds it. At a <c>varchar</c> parameter its code page may
    /// change that text before the procedure reads it, so the witness isn't named; at <c>nvarchar</c> it is.
    /// </summary>
    [Fact]
    public void A_witness_outside_ascii_is_not_named_at_a_code_paged_parameter()
    {
        var sized = Edit(PlaceLines, "'$.sku'", "'$.\"café\"'");
        static string Narrowed(string procedure) => Edit(procedure, "sku varchar(20) '", "sku varchar(10) '");

        Assert.Contains(
            Content(Crate(sized), Crate(Narrowed(sized))),
            f => f.StartsWith("refused:", StringComparison.Ordinal) && f.Contains("{\"café\":\"xxxxxxxxxxx\"}", StringComparison.Ordinal));

        var paged = Edit(sized, "@lines nvarchar(max)", "@lines varchar(max)");
        Assert.DoesNotContain(Content(Crate(paged), Crate(Narrowed(paged))), f => f.Contains("café\":\"x", StringComparison.Ordinal));
    }
}
