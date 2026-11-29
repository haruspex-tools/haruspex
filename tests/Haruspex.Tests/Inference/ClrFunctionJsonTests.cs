using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// JSON a CLR function returns, declared: a scalar function's value by <c>functions</c> in the config file or by the extended
/// property <c>haruspex.jsonSchema</c> on the function, and a table function's column by <c>columns</c> or by the property on the
/// column. Each call or read is typed by the schema, its NULL kept wherever the server can give it; it is recorded as declared,
/// with the claim on each object that reads it; the two forms must agree; and what can't be declared is said. Why:
/// docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md. That the server reads a CLR function's text as it reads any
/// string's is observed in <c>ClrJsonObservationTests</c>.
/// </summary>
public class ClrFunctionJsonTests
{
    private const string Objects = """
        CREATE SCHEMA rest;
        GO
        CREATE SCHEMA io;
        GO
        CREATE SCHEMA shop;
        GO
        CREATE TABLE shop.plan_request (id int NOT NULL PRIMARY KEY, body nvarchar(max) NULL);
        GO
        CREATE FUNCTION rest.get_plan(@id int) RETURNS nvarchar(max) AS EXTERNAL NAME RestTools.[Rest].GetPlan;
        GO
        CREATE FUNCTION rest.get_plan_strict(@id int) RETURNS nvarchar(4000) WITH RETURNS NULL ON NULL INPUT AS EXTERNAL NAME RestTools.[Rest].GetPlan;
        GO
        CREATE FUNCTION rest.count_plans(@id int) RETURNS int AS EXTERNAL NAME RestTools.[Rest].CountPlans;
        GO
        CREATE FUNCTION rest.plan_of(@id int) RETURNS nvarchar(max) AS BEGIN RETURN rest.get_plan(@id); END;
        GO
        CREATE FUNCTION rest.made_plan(@id int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT @id AS id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER); END;
        GO
        CREATE FUNCTION io.read_lines(@path nvarchar(260)) RETURNS TABLE (line_no int, payload nvarchar(max), tag nchar(4))
            AS EXTERNAL NAME FileTools.[Lines].ReadAll;
        GO
        CREATE FUNCTION io.t_lines(@path nvarchar(260)) RETURNS TABLE AS RETURN SELECT r.id AS line_no, r.body AS payload FROM shop.plan_request AS r;
        GO
        CREATE VIEW rest.plans AS SELECT r.id, rest.get_plan(r.id) AS plan_text FROM shop.plan_request AS r;
        GO
        """;

    private const string Plan = """
        { "type": "object", "required": ["tier"], "properties": {
            "tier": { "enum": ["free", "pro"] },
            "seats": { "type": "integer", "format": "int32" } } }
        """;

    private const string Line = """
        { "type": "object", "required": ["sku"], "properties": {
            "sku": { "type": "string", "maxLength": 20 },
            "qty": { "type": "integer", "format": "int32" } } }
        """;

    private const string PlanText = "SELECT rest.get_plan(1) AS plan_text;";
    private const string Nested = "SELECT p.id, json_query(rest.get_plan(p.id)) AS [plan] FROM shop.plan_request AS p FOR JSON PATH;";
    private const string Lines = "SELECT l.line_no, json_value(l.payload, '$.sku') AS sku, j.qty FROM io.read_lines(N'/data/stock.jsonl') AS l CROSS APPLY OPENJSON(l.payload) WITH (sku nvarchar(20), qty int) AS j;";

    private const string Functions = """ "functions": { "rest.get_plan": { "json": "schemas/plan.schema.json" } } """;
    private const string Columns = """ "columns": { "io.read_lines.payload": { "json": "schemas/line.schema.json" } } """;

    private static string OnFunction(string function = "get_plan", string schema = "schemas/plan.schema.json") =>
        $"EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'{schema}', N'SCHEMA', N'rest', N'FUNCTION', N'{function}';";

    private static string OnColumn(string function = "read_lines", string schema = "schemas/line.schema.json", string owner = "io") =>
        $"EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'{schema}', N'SCHEMA', N'{owner}', N'FUNCTION', N'{function}', N'COLUMN', N'payload';";

    /// <summary>
    /// Infers <c>dbo.p</c>, whose body is <paramref name="body"/>, beside the objects, with <paramref name="annotations"/> (a script of
    /// its own) and <paramref name="config"/> as the config file's members.
    /// </summary>
    private static Outcome<IrDocument> Run(string body, string annotations = "", string config = "", string? plan = null)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", Objects);
        dir.File("db/p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}");
        if (annotations.Length > 0)
            dir.File("db/annotations.sql", annotations);
        dir.File("schemas/plan.schema.json", plan ?? Plan);
        dir.File("schemas/copy.schema.json", Plan);
        dir.File("schemas/line.schema.json", Line);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.DoesNotContain(project.Diagnostics, d => d.IsError);
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ {{config}} }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return project.Infer(project.Procedures, read.Expected());
    }

    private static IrField FieldOf(IrDocument doc, string name) =>
        Assert.Single(Fields(doc, (Object(doc, "dbo.p").Results ?? throw new InvalidOperationException("unknown"))[0].Type), f => f.Name == name);

    private static string[] Values(IrType type) => [.. (type as IrScalar)?.Facets?.Values?.Items.Select(v => v.Text) ?? []];

    /// <summary>The object type JSON text of <paramref name="field"/> parses to, or that it nests live.</summary>
    private static IrObjectType Content(IrDocument doc, IrField field) => field.Type switch
    {
        IrJsonText { Content: IrRef reference } => doc.Types[reference.Name],
        IrRef reference => doc.Types[reference.Name],
        var other => throw new InvalidOperationException($"not JSON of an object: {other}"),
    };

    private static (string Code, string Message) Only(Outcome<IrDocument> run)
    {
        var found = Assert.Single(run.Diagnostics);
        return (found.Code.ToString(), found.Message);
    }

    // ---- a scalar function's value --------------------------------------------------------------------------------

    [Fact]
    public void A_declared_clr_functions_value_is_json_text_of_its_schema_and_stays_nullable_as_its_result()
    {
        var field = FieldOf(Run(PlanText, config: Functions).Expected(), "plan_text");

        var text = Assert.IsType<IrJsonText>(field.Type);
        Assert.NotNull(text.Content);
        Assert.True(field.Nullable);
        Assert.Contains(IrNullRule.FunctionResult, Rules(field));
    }

    [Fact]
    public void Json_query_of_a_declared_clr_function_nests_the_schemas_object_and_a_key_is_typed_by_it()
    {
        var doc = Run(Nested, config: Functions).Expected();
        var plan = FieldOf(doc, "plan");

        Assert.Equal(IrPresence.OmittedWhenNull, plan.Presence);
        var tier = Assert.Single(Content(doc, plan).Fields, f => f.Name == "tier");
        Assert.Equal(["free", "pro"], Values(tier.Type));
    }

    [Fact]
    public void A_path_into_a_declared_clr_functions_value_walks_its_schema()
    {
        var doc = Run("SELECT json_value(rest.get_plan(1), '$.tier') AS tier, json_value(rest.get_plan(1), '$.seats') AS seats;", config: Functions).Expected();

        Assert.Equal(["free", "pro"], Values(FieldOf(doc, "tier").Type));
        Assert.True(FieldOf(doc, "tier").Nullable);
        Assert.True(FieldOf(doc, "seats").Nullable);
    }

    [Fact]
    public void A_filter_proves_nothing_of_a_declared_clr_functions_value_the_server_may_compute_again()
    {
        var field = FieldOf(
            Run("SELECT x.v FROM (SELECT rest.get_plan(r.id) AS v FROM shop.plan_request AS r) AS x WHERE x.v IS NOT NULL;", config: Functions).Expected(),
            "v");

        Assert.IsType<IrJsonText>(field.Type);
        Assert.True(field.Nullable);
        Assert.Contains(IrNullRule.ComputedAgain, Rules(field));
    }

    [Fact]
    public void A_declared_clr_function_returning_null_on_null_input_keeps_that_reason()
    {
        var field = FieldOf(
            Run("SELECT rest.get_plan_strict(CAST(NULL AS int)) AS plan_text;", config: """ "functions": { "rest.get_plan_strict": { "json": "schemas/plan.schema.json" } } """).Expected(),
            "plan_text");

        Assert.IsType<IrJsonText>(field.Type);
        Assert.Contains(IrNullRule.NullInput, Rules(field));
    }

    [Fact]
    public void An_annotation_on_a_clr_function_declares_what_the_same_entry_in_the_config_file_declares()
    {
        var annotated = Run(Nested, OnFunction()).Expected();
        var configured = Run(Nested, config: Functions).Expected();

        Assert.Equal(configured.Objects, annotated.Objects);
        Assert.Equal(configured.Functions, annotated.Functions);
        Assert.Equal(configured.Overrides, annotated.Overrides);
    }

    [Fact]
    public void A_clr_functions_declaration_is_recorded_with_its_files_and_the_claim_of_the_object_that_calls_it()
    {
        var doc = Run(Nested, config: Functions).Expected();

        Assert.Equal(IrDocument.FunctionsVersion, doc.Version);
        var declared = Assert.Single(doc.Functions);
        Assert.Equal("rest.get_plan", declared.Function);
        Assert.Null(declared.Column);
        Assert.Equal("schemas/plan.schema.json", declared.Schema);
        Assert.Equal(64, Assert.Single(declared.Files).Value.Length);
        var claim = Assert.Single(doc.Overrides);
        Assert.Equal(("dbo.p", IrOverrideSetting.FunctionJson, "rest.get_plan"), (claim.Object, claim.Setting, claim.Via));
    }

    [Theory]
    [InlineData("SELECT rest.plan_of(1) AS plan_text;")]
    [InlineData("SELECT v.plan_text FROM rest.plans AS v;")]
    public void An_object_that_reaches_a_declared_clr_function_through_another_lists_the_claim(string body)
    {
        var doc = Run(body, config: Functions).Expected();

        var claim = Assert.Single(doc.Overrides);
        Assert.Equal((IrOverrideSetting.FunctionJson, "rest.get_plan"), (claim.Setting, claim.Via));
    }

    [Fact]
    public void A_declaration_nothing_reads_is_not_recorded_and_leaves_the_version_as_it_was()
    {
        var doc = Run("SELECT 1 AS one;", config: Functions).Expected();

        Assert.Empty(doc.Functions);
        Assert.Empty(doc.Overrides);
        Assert.NotEqual(IrDocument.FunctionsVersion, doc.Version);
    }

    [Fact]
    public void A_changed_schema_file_of_a_declared_clr_function_is_a_change_check_reports()
    {
        var before = Run(Nested, config: Functions).Expected();
        var after = Run(Nested, config: Functions, plan: Plan.Replace("\"pro\"", "\"pro\", \"team\"", StringComparison.Ordinal)).Expected();

        Assert.Contains(IrComparison.Compare(before, after), c => c.Kind == IrChangeKind.FunctionDeclarationChanged && c.Path == "functions[\"rest.get_plan\"]");
    }

    [Fact]
    public void The_config_file_and_the_sql_must_name_the_same_schema_for_a_clr_function()
    {
        Assert.Single(Run(Nested, OnFunction(), Functions).Expected().Functions);

        var (code, message) = Only(Run(Nested, OnFunction(schema: "schemas/copy.schema.json"), Functions));
        Assert.Equal("HAR4114", code);
        Assert.Contains("rest.get_plan", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clr_functions_schema_that_allows_null_at_its_top_is_refused()
    {
        // Named in the SQL, so that the schema is read with the project rather than with the config file.
        var (code, _) = Only(Run(Nested, OnFunction(), plan: """{ "type": ["object", "null"] }"""));

        Assert.Equal("HAR3115", code);
    }

    // ---- what can't be declared -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("rest.plan_of", "T-SQL function, whose JSON is inferred from its body")]
    [InlineData("rest.count_plans", "only in nvarchar")]
    [InlineData("io.read_lines", "declare the column that holds JSON")]
    [InlineData("io.t_lines", "declare the table column it reads")]
    [InlineData("rest.missing", "there is no function rest.missing")]
    public void A_functions_entry_for_anything_but_a_clr_scalar_function_of_nvarchar_is_har4118(string function, string why)
    {
        var (code, message) = Only(Run(PlanText, config: $$""" "functions": { "{{function}}": { "json": "schemas/plan.schema.json" } } """));

        Assert.Equal("HAR4118", code);
        Assert.Contains(why, message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_annotation_on_a_t_sql_scalar_function_is_a_warning_that_says_its_json_is_inferred()
    {
        var run = Run("SELECT rest.made_plan(1) AS made;", OnFunction("made_plan"));

        var (code, message) = Only(run);
        Assert.Equal("HAR4116", code);
        Assert.Contains("inferred from its body", message, StringComparison.Ordinal);
        Assert.Empty(run.Expected().Functions);
    }

    [Fact]
    public void An_annotation_on_a_clr_function_of_another_type_is_har4118()
    {
        var (code, _) = Only(Run(PlanText, OnFunction("count_plans")));

        Assert.Equal("HAR4118", code);
    }

    // ---- a table function's column --------------------------------------------------------------------------------

    [Fact]
    public void A_declared_clr_table_functions_column_is_read_by_its_schema_and_stays_nullable()
    {
        var doc = Run(Lines, config: Columns).Expected();

        var sku = FieldOf(doc, "sku");
        Assert.True(sku.Nullable);
        Assert.Equal(20, ((IrScalar)sku.Type).Facets?.Length?.Value);
        Assert.True(FieldOf(doc, "qty").Nullable);
    }

    [Fact]
    public void A_clr_table_functions_column_is_recorded_as_its_functions_declaration_with_the_claim()
    {
        var doc = Run(Lines, config: Columns).Expected();

        Assert.Equal(IrDocument.FunctionsVersion, doc.Version);
        Assert.Empty(doc.Columns);
        var declared = Assert.Single(doc.Functions);
        Assert.Equal(("io.read_lines", "payload"), (declared.Function, declared.Column));
        var claim = Assert.Single(doc.Overrides);
        Assert.Equal((IrOverrideSetting.FunctionJson, "io.read_lines.payload"), (claim.Setting, claim.Via));
    }

    [Fact]
    public void An_annotation_on_a_clr_table_functions_column_declares_what_columns_declares()
    {
        var annotated = Run(Lines, OnColumn()).Expected();
        var configured = Run(Lines, config: Columns).Expected();

        Assert.Equal(configured.Objects, annotated.Objects);
        Assert.Equal(configured.Functions, annotated.Functions);
        Assert.Equal(configured.Overrides, annotated.Overrides);
        var (code, _) = Only(Run(Lines, OnColumn(schema: "schemas/copy.schema.json"), Columns));
        Assert.Equal("HAR4114", code);
    }

    [Fact]
    public void A_declared_clr_table_functions_column_nests_in_for_json_auto_where_it_stands()
    {
        var doc = Run("SELECT r.id, json_query(l.payload) AS line FROM shop.plan_request AS r CROSS APPLY io.read_lines(r.body) AS l FOR JSON AUTO;", config: Columns).Expected();

        var line = FieldOf(doc, "line");
        Assert.Equal(IrPresence.OmittedWhenNull, line.Presence);
        Assert.Contains(Content(doc, line).Fields, f => f.Name == "sku");
    }

    [Theory]
    [InlineData(""" "columns": { "io.t_lines.payload": { "json": "schemas/line.schema.json" } } """, "", "holds what its query returns")]
    [InlineData("", "t_lines", "holds what its query returns")]
    [InlineData(""" "columns": { "io.read_lines.tag": { "json": "schemas/line.schema.json" } } """, "", "only in nvarchar")]
    [InlineData(""" "columns": { "io.read_lines.nothing": { "json": "schemas/line.schema.json" } } """, "", "has no column nothing")]
    public void A_t_sql_table_functions_column_and_a_clr_ones_not_of_nvarchar_are_har4113(string config, string annotated, string why)
    {
        var (code, message) = Only(Run(Lines, annotated.Length == 0 ? "" : OnColumn(annotated), config));

        Assert.Equal("HAR4113", code);
        Assert.Contains(why, message, StringComparison.Ordinal);
    }
}
