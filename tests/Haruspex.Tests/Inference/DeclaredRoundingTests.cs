using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A parameter declared to hold JSON of a schema that allows a number a <c>WITH</c> column certain to run can't hold: HAR2108 names
/// the number, what the column makes of it and the remedies, and the declaration still wins. Silent wherever the column holds every
/// number the declaration allows there, or the read may not run. Why:
/// docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md. That each number named is changed on the server, under every
/// session, and that each remedy's numbers aren't, is observed in <c>DeclaredRoundingObservationTests</c>.
/// </summary>
public class DeclaredRoundingTests
{
    /// <summary>Infers <paramref name="sql"/> (<c>dbo.p</c>), with its parameter <c>@p</c> declared to hold <paramref name="schema"/>.</summary>
    private static Outcome<IrDocument> Run(string sql, string schema)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", sql);
        dir.File("schemas/p.schema.json", schema);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.DoesNotContain(project.Diagnostics, d => d.IsError);
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "dbo.p.@p": { "jsonSchema": "schemas/p.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return project.Infer(project.Procedures, read.Expected());
    }

    /// <summary>The messages of the run's HAR2108 warnings, in order.</summary>
    private static string[] Changed(Outcome<IrDocument> run) =>
        [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2108").Select(d => d.Message)];

    /// <summary>A procedure that reads <c>$.v</c> of <c>@p</c> as <paramref name="type"/>, with <c>OPENJSON … WITH</c>.</summary>
    private static string Reads(string type, string parameter = "nvarchar(max)") =>
        $"CREATE PROCEDURE dbo.p @p {parameter} AS SELECT v FROM OPENJSON(@p) WITH (v {type} '$.v');";

    /// <summary>An object whose key <c>v</c> is <paramref name="v"/>.</summary>
    private static string Holding(string v) => $$"""{ "type": "object", "properties": { "v": {{v}} } }""";

    private const string Step = "also ends this warning, as a contract with the procedure's callers, but the generated function doesn't check \"multipleOf\" yet, so a caller that breaks it is still rounded.";

    // ---- what is warned of ------------------------------------------------------------------------------------------

    [Fact]
    public void A_number_with_a_digit_past_a_decimal_s_scale_is_warned_of_with_what_the_column_makes_of_it_and_the_remedies()
    {
        var run = Run(Reads("decimal(9,2)"), Holding("""{ "type": "number", "minimum": 0 }"""));

        Assert.Equal(
            [
                "dbo.p's @p is declared to allow {\"v\":1.005}, which the procedure changes: OPENJSON(@p) WITH (v decimal(9,2) '$.v') reads $.v as decimal(9,2), which rounds 1.005 there to 1.01 without an error (with NUMERIC_ROUNDABORT on it fails instead, or reads NULL or a value read before where ANSI_WARNINGS and ARITHABORT are off), and the declaration allows such numbers there. Read $.v at a scale that holds every number declared there, giving it \"minimum\" and \"maximum\" there first, as no scale holds every number. Declaring \"multipleOf\": 0.01 also ends this warning, as a contract with the procedure's callers, but the generated function doesn't check \"multipleOf\" yet, so a caller that breaks it is still rounded.",
            ],
            Changed(run));
        Assert.All(run.Diagnostics.Where(d => d.Code.ToString() == "HAR2108"), d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
    }

    [Theory]
    [InlineData("decimal(5,0)", "{\"v\":1.5}", "rounds 1.5 there to 2 without an error", "Read $.v at a scale that holds every number declared there, giving it \"minimum\" and \"maximum\" there first, as no scale holds every number, or declare it \"integer\", which the generated function checks. Declaring \"multipleOf\": 1 ")]
    [InlineData("decimal(38,0)", "{\"v\":1.5}", "rounds 1.5 there to 2 without an error", "or declare it \"integer\"")]
    [InlineData("numeric(9,2)", "{\"v\":1.005}", "rounds 1.005 there to 1.01 without an error", "Declaring \"multipleOf\": 0.01 ")]
    [InlineData("decimal(2,2)", "{\"v\":0.005}", "rounds 0.005 there to 0.01 without an error", "Declaring \"multipleOf\": 0.01 ")]
    [InlineData("decimal(38,10)", "{\"v\":1.00000000005}", "rounds 1.00000000005 there to 1.0000000001 without an error", "Declaring \"multipleOf\": 0.0000000001 ")]
    [InlineData("money", "{\"v\":1.00005}", "rounds 1.00005 there to 1.0001 without an error, whatever the session's options", "Read $.v as a decimal of a scale that holds every number declared there, giving it \"minimum\" and \"maximum\" there first, as no scale holds every number. Declaring \"multipleOf\": 0.0001 ")]
    [InlineData("smallmoney", "{\"v\":1.00005}", "rounds 1.00005 there to 1.0001 without an error, whatever the session's options", "Declaring \"multipleOf\": 0.0001 ")]
    [InlineData("real", "{\"v\":0.1}", "rounds 0.1 there to the nearest number a real holds, without an error", "Read $.v as float, which holds every number a caller sends, or declare it \"integer\" with \"minimum\" and \"maximum\" within -16777216 and 16777216, which the generated function checks.")]
    public void Each_type_that_can_t_hold_a_number_is_warned_of_with_its_witness_and_remedy(string type, string witness, string change, string remedy)
    {
        var message = Assert.Single(Changed(Run(Reads(type), Holding("""{ "type": "number" }"""))));

        Assert.StartsWith($"dbo.p's @p is declared to allow {witness}, which the procedure changes: OPENJSON(@p) WITH (v {type} '$.v') reads $.v as {type}, ", message);
        Assert.Contains(change, message);
        Assert.Contains(remedy, message);
        if (type != "real")
            Assert.EndsWith(Step, message);
    }

    [Fact]
    public void Decimal_s_rounding_names_numeric_roundabort_and_money_s_and_real_s_do_not()
    {
        Assert.Contains("NUMERIC_ROUNDABORT", Assert.Single(Changed(Run(Reads("decimal(9,2)"), Holding("""{ "type": "number" }""")))));
        Assert.DoesNotContain("NUMERIC_ROUNDABORT", Assert.Single(Changed(Run(Reads("money"), Holding("""{ "type": "number" }""")))));
        Assert.DoesNotContain("NUMERIC_ROUNDABORT", Assert.Single(Changed(Run(Reads("real"), Holding("""{ "type": "number" }""")))));
    }

    [Theory]
    [InlineData("""{ "type": "number", "minimum": 10, "maximum": 20 }""", "{\"v\":10.005}", "to 10.01")]
    [InlineData("""{ "type": "number", "exclusiveMinimum": 10, "maximum": 20 }""", "{\"v\":10.005}", "to 10.01")]
    [InlineData("""{ "type": "number", "minimum": -20, "maximum": -10 }""", "{\"v\":-19.995}", "to -20.00")]
    [InlineData("""{ "type": "number", "minimum": 10.125, "maximum": 20 }""", "{\"v\":10.125}", "to 10.13")]
    [InlineData("""{ "enum": [1.5, 2.25] }""", "{\"v\":2.25}", "to 2.3")]
    [InlineData("""{ "const": -0.75 }""", "{\"v\":-0.75}", "to -0.8")]
    public void The_witness_is_found_inside_the_declaration_s_bounds_and_among_its_listed_numbers(string v, string witness, string held)
    {
        var scale = v.Contains("enum", StringComparison.Ordinal) || v.Contains("const", StringComparison.Ordinal) ? "decimal(9,1)" : "decimal(9,2)";
        var message = Assert.Single(Changed(Run(Reads(scale), Holding(v))));

        Assert.StartsWith($"dbo.p's @p is declared to allow {witness}, which the procedure changes", message);
        Assert.Contains(held, message);
        Assert.DoesNotContain("no scale holds every number", message);
    }

    /// <summary>
    /// A number of more than 15 significant digits is never the witness: <c>JSON.stringify</c> writes the double it reads as with other
    /// digits, so no caller through the generated function sends that text. The bound below is passed over for the maximum moved inward.
    /// </summary>
    [Fact]
    public void A_bound_of_more_than_fifteen_significant_digits_is_not_the_witness()
    {
        var message = Assert.Single(Changed(Run(Reads("decimal(9,2)"), Holding("""{ "type": "number", "minimum": 0.12345678901234567, "maximum": 0.2 }"""))));

        Assert.StartsWith("dbo.p's @p is declared to allow {\"v\":0.195}, which the procedure changes", message);
    }

    [Theory]
    [InlineData("""{ "enum": [0.1234567890123456] }""")]
    [InlineData("""{ "const": 0.12345678901234567 }""")]
    [InlineData("""{ "enum": [1.0000000000000005, 2] }""")]
    public void A_listed_number_of_more_than_fifteen_significant_digits_is_not_the_witness(string v) =>
        Assert.Empty(Changed(Run(Reads("decimal(9,2)"), Holding(v))));

    [Fact]
    public void A_witness_that_rounds_past_the_range_is_left_to_har2107()
    {
        // At decimal(2,2) the range is -0.99 to 0.99: 0.999 and 0.9985 round to 1.00, an overflow; 0.005 rounds within it.
        var message = Assert.Single(Changed(Run(Reads("decimal(2,2)"), Holding("""{ "type": "number", "minimum": 0.9, "maximum": 0.999 }"""))));

        Assert.StartsWith("dbo.p's @p is declared to allow {\"v\":0.905}, which the procedure changes", message);
    }

    [Fact]
    public void A_json_parameter_s_number_is_changed_too() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow {\"v\":1.005}, which the procedure changes",
            Assert.Single(Changed(Run(Reads("decimal(9,2)", "json"), Holding("""{ "type": "number" }""")))));

    [Fact]
    public void A_witness_reaches_a_row_read_from_an_array() =>
        Assert.StartsWith(
            "dbo.p's @p is declared to allow [{\"v\":1.005}], which the procedure changes: OPENJSON(@p) WITH (v decimal(9,2) '$.v') reads $[].v as decimal(9,2)",
            Assert.Single(Changed(Run(Reads("decimal(9,2)"), $$"""{ "type": "array", "items": {{Holding("""{ "type": "number" }""")}} }"""))));

    [Fact]
    public void The_declaration_still_wins_where_a_number_is_changed()
    {
        var doc = Run(Reads("decimal(9,2)"), Holding("""{ "type": "number" }""")).Expected();

        var parameter = Assert.Single(Object(doc, "dbo.p").Parameters);
        Assert.Null(parameter.InferredContent);
    }

    // ---- what each remedy ends ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("decimal(5,0)", """{ "type": "integer" }""")]
    [InlineData("decimal(38,0)", """{ "type": "integer" }""")]
    [InlineData("decimal(9,2)", """{ "type": "integer" }""")]
    [InlineData("decimal(9,2)", """{ "type": "number", "multipleOf": 0.01 }""")]
    [InlineData("decimal(9,2)", """{ "type": "number", "multipleOf": 0.05 }""")]
    [InlineData("numeric(9,2)", """{ "type": "number", "multipleOf": 0.01 }""")]
    [InlineData("decimal(5,0)", """{ "type": "number", "multipleOf": 1 }""")]
    [InlineData("decimal(38,10)", """{ "type": "number", "multipleOf": 0.0000000001 }""")]
    [InlineData("money", """{ "type": "number", "multipleOf": 0.0001 }""")]
    [InlineData("smallmoney", """{ "type": "number", "multipleOf": 0.0001 }""")]
    [InlineData("money", """{ "type": "integer" }""")]
    [InlineData("real", """{ "type": "integer", "minimum": -16777216, "maximum": 16777216 }""")]
    [InlineData("float", """{ "type": "number" }""")]
    public void Each_remedy_ends_the_warning(string type, string v) =>
        Assert.Empty(Changed(Run(Reads(type), Holding(v))));

    [Theory]
    [InlineData("decimal(9,2)", """{ "type": "number", "multipleOf": 0.001 }""", "{\"v\":1.005}")]
    [InlineData("decimal(9,2)", """{ "type": "number", "multipleOf": 0.005 }""", "{\"v\":1.005}")]
    [InlineData("money", """{ "type": "number", "multipleOf": 0.00001 }""", "{\"v\":1.00005}")]
    [InlineData("decimal(5,0)", """{ "type": "number", "multipleOf": 0.5 }""", "{\"v\":1.5}")]
    [InlineData("real", """{ "type": "integer" }""", "{\"v\":16777217}")]
    [InlineData("real", """{ "type": "integer", "minimum": 0, "maximum": 16777218 }""", "{\"v\":16777217}")]
    public void A_remedy_too_fine_for_the_column_does_not_end_it(string type, string v, string witness) =>
        Assert.StartsWith($"dbo.p's @p is declared to allow {witness}, which the procedure changes", Assert.Single(Changed(Run(Reads(type), Holding(v)))));

    // ---- what is left silent ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("decimal(38,10)", """{ "type": "number", "minimum": 0, "maximum": 1, "multipleOf": 0.25 }""")]
    [InlineData("decimal(9,2)", """{ "enum": [1.5, 2.25] }""")]
    [InlineData("decimal(9,2)", """{ "type": "number", "minimum": 5, "maximum": 5 }""")]
    [InlineData("bigint", """{ "type": "integer" }""")]
    [InlineData("decimal(38,0)", """{ "type": "integer", "minimum": 0 }""")]
    public void A_column_that_holds_every_number_declared_is_silent(string type, string v) =>
        Assert.Empty(Changed(Run(Reads(type), Holding(v))));

    [Fact]
    public void A_read_not_certain_to_run_is_silent() =>
        Assert.Empty(Changed(Run(
            "CREATE PROCEDURE dbo.p @p nvarchar(max), @go bit AS IF @go = 1 SELECT v FROM OPENJSON(@p) WITH (v decimal(9,2) '$.v');",
            Holding("""{ "type": "number" }"""))));

    [Fact]
    public void A_cast_of_json_value_rounds_alike_but_is_not_followed() =>
        Assert.Empty(Changed(Run(
            "CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT CAST(JSON_VALUE(@p, '$.v') AS decimal(9,2)) AS v;",
            Holding("""{ "type": "number" }"""))));

    [Fact]
    public void A_multiple_the_candidates_miss_is_silent() =>
        // 0.007 is a multiple, and decimal(9,2) rounds it; none of the numbers tried is one. Silence says nothing.
        Assert.Empty(Changed(Run(Reads("decimal(9,2)"), Holding("""{ "type": "number", "multipleOf": 0.007 }"""))));
}
