using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Config;

/// <summary>
/// A procedure's results declared in the SQL: the extended property <c>haruspex.results</c> on the procedure names a file holding
/// what a <c>procedures</c> entry declares, read from scripts and packages alike, and declared under every rule of the config
/// file's <c>results</c> (compared with inference, a claim on every caller, never beside <c>paths</c>). Where the config file
/// declares the same procedure the two must say the same, and what can't be read is an error. Why:
/// docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md. That the server takes the property on a CLR procedure
/// and refuses it on a numbered one is observed in <c>ClrResultsObservationTests</c>.
/// </summary>
public class ResultsAnnotationTests
{
    private const string Objects = """
        CREATE SCHEMA dir;
        GO
        CREATE TABLE dir.member (member_id int NOT NULL PRIMARY KEY, name nvarchar(64) NULL);
        GO
        CREATE PROCEDURE dir.apply_changes @group nvarchar(64) AS EXTERNAL NAME DirTools.[Groups].Apply;
        GO
        CREATE PROCEDURE dir.reconcile @group nvarchar(64) AS
        EXEC dir.apply_changes @group;
        GO
        CREATE PROCEDURE dir.list_members AS
        SELECT m.member_id, m.name FROM dir.member AS m;
        GO
        CREATE FUNCTION dir.member_count() RETURNS int AS BEGIN RETURN 1; END;
        GO
        """;

    private const string Changes = """
        {
          "results": { "rowset": { "type": "object", "properties": {
              "member_id": { "type": "integer", "format": "int32" },
              "action": { "enum": ["add", "remove"] },
              "error": { "type": ["string", "null"] } } } },
          "why": "a CLR procedure: DirTools applies each change to the group and returns a row for it"
        }
        """;

    private const string ChangesInConfig = """
        "results": { "rowset": { "type": "object", "properties": {
            "member_id": { "type": "integer", "format": "int32" },
            "action": { "enum": ["add", "remove"] },
            "error": { "type": ["string", "null"] } } } },
        "why": "a CLR procedure: DirTools applies each change to the group and returns a row for it"
        """;

    private const string Why = "a CLR procedure: DirTools applies each change to the group and returns a row for it";

    private static string On(string procedure = "apply_changes", string file = "schemas/apply-changes.results.json", string property = "haruspex.results") =>
        $"EXEC sp_addextendedproperty N'{property}', N'{file}', N'SCHEMA', N'dir', N'PROCEDURE', N'{procedure}';";

    /// <summary>
    /// Infers <paramref name="selected"/> from the objects, with <paramref name="annotations"/> (a script of its own), the results
    /// file <paramref name="results"/> at <c>schemas/apply-changes.results.json</c>, any <paramref name="files"/>, and
    /// <paramref name="config"/> as the config file's members.
    /// </summary>
    private static Outcome<IrDocument> Run(string selected, string annotations, string config = "", string results = Changes, params (string Path, string Text)[] files)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", Objects);
        if (annotations.Length > 0)
            dir.File("db/annotations.sql", annotations);
        dir.File("schemas/apply-changes.results.json", results);
        foreach (var (path, text) in files)
            dir.File(path, text);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.DoesNotContain(project.Diagnostics, d => d.IsError);
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ {{config}} }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        var dot = selected.IndexOf('.', StringComparison.Ordinal);
        return project.Infer([new ObjectName(selected[..dot], selected[(dot + 1)..])], read.Expected());
    }

    private static (string Code, string Message) Only(Outcome<IrDocument> run)
    {
        var found = Assert.Single(run.Diagnostics);
        return (found.Code.ToString(), found.Message);
    }

    private static IrObjectType Row(IrDocument doc, string id, int set = 0) =>
        doc.Types[Assert.IsType<IrRef>(Assert.IsType<IrArray>((Object(doc, id).Results ?? throw new InvalidOperationException("unknown"))[set].Type).Items).Name];

    // ---- declaring --------------------------------------------------------------------------------------------------

    [Fact]
    public void A_procedures_results_are_declared_by_the_file_its_property_names()
    {
        var run = Run("dir.apply_changes", On());
        var doc = run.Expected();

        Assert.Empty(run.Diagnostics);
        var row = Row(doc, "dir.apply_changes");
        Assert.Equal(["member_id", "action", "error"], row.Fields.Select(f => f.Name));
        Assert.Equal(["add", "remove"], (row.Fields[1].Type as IrScalar)?.Facets?.Values?.Items.Select(v => v.Text));
        Assert.True(row.Fields[2].Nullable);
        Assert.False(row.Fields[0].Nullable);
        Assert.DoesNotContain(doc.Unknowns, u => u.Object == "dir.apply_changes");
        Assert.Equal([new IrOverride("dir.apply_changes", "results", IrOverrideSetting.Results, Why)], doc.Overrides);
    }

    [Fact]
    public void A_caller_carries_the_claim_and_the_declared_rows()
    {
        var doc = Run("dir.reconcile", On()).Expected();

        Assert.Equal(["member_id", "action", "error"], Row(doc, "dir.reconcile").Fields.Select(f => f.Name));
        Assert.Equal([new IrOverride("dir.reconcile", "results", IrOverrideSetting.Results, Why) { Via = "dir.apply_changes" }], doc.Overrides);
    }

    [Fact]
    public void The_name_is_compared_ignoring_case_and_the_procedure_as_the_server_names_it()
    {
        var doc = Run("dir.apply_changes", "EXEC sp_addextendedproperty N'HARUSPEX.RESULTS', N'schemas/apply-changes.results.json', N'schema', N'DIR', N'procedure', N'Apply_Changes';").Expected();

        Assert.Equal(3, Row(doc, "dir.apply_changes").Fields.Count);
    }

    [Fact]
    public void A_pointer_names_the_declaration_inside_a_file_of_several()
    {
        var doc = Run(
            "dir.reconcile",
            On(file: "schemas/dir.results.json#/apply_changes"),
            files: ("schemas/dir.results.json", $$"""{ "apply_changes": {{Changes}}, "other": { "results": "none", "why": "x" } }""")).Expected();

        Assert.Equal(3, Row(doc, "dir.reconcile").Fields.Count);
    }

    [Fact]
    public void A_schema_the_file_names_is_relative_to_the_file()
    {
        var doc = Run(
            "dir.apply_changes",
            On(),
            results: """{ "results": { "rowset": "rows/change.schema.json" }, "why": "x" }""",
            files: ("schemas/rows/change.schema.json", """{ "type": "object", "properties": { "member_id": { "type": "integer" } } }""")).Expected();

        Assert.Equal(["member_id"], Row(doc, "dir.apply_changes").Fields.Select(f => f.Name));
    }

    [Fact]
    public void None_declares_no_result_sets()
    {
        var doc = Run("dir.apply_changes", On(), results: """{ "results": "none", "why": "it only writes the directory" }""").Expected();

        Assert.Empty(Object(doc, "dir.apply_changes").Results!);
    }

    [Fact]
    public void A_packages_property_declares_as_a_scripts_does()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/apply-changes.results.json", Changes);
        TestPackage.Write(
            Path.Combine(dir.Path, "dir.dacpac"),
            TestPackage.Procedure("dir", "apply_changes", "DECLARE @sql nvarchar(max) = N'SELECT 1 AS member_id'; EXEC sp_executesql @sql;")
                + TestPackage.Procedure("dir", "reconcile", "EXEC dir.apply_changes;")
                + """<Element Type="SqlExtendedProperty" Name="[SqlProcedure].[dir].[apply_changes].[haruspex.results]"><Property Name="Value"><Value><![CDATA[N'schemas/apply-changes.results.json']]></Value></Property></Element>""");
        var package = SqlProject.LoadPackage(Path.Combine(dir.Path, "dir.dacpac"), []);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("{}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();

        var doc = package.Infer([new("dir", "reconcile")], config).Expected();

        Assert.Equal(["member_id", "action", "error"], Row(doc, "dir.reconcile").Fields.Select(f => f.Name));
        Assert.Contains(doc.Overrides, o => o.Setting == IrOverrideSetting.Results && o.Via == "dir.apply_changes");
    }

    [Fact]
    public void A_changed_file_is_a_change_check_reports()
    {
        var before = Run("dir.reconcile", On()).Expected();
        var after = Run("dir.reconcile", On(), results: Changes.Replace("\"remove\"", "\"remove\", \"keep\"", StringComparison.Ordinal)).Expected();

        Assert.NotEmpty(IrComparison.Compare(before, after));
    }

    // ---- the rules of declared results ---------------------------------------------------------------------------------

    [Fact]
    public void A_declaration_the_inference_agrees_with_is_a_warning_at_the_property_naming_it()
    {
        var run = Run(
            "dir.list_members",
            On("list_members"),
            results: """{ "results": { "rowset": { "type": "object", "properties": { "member_id": { "type": "integer" }, "name": { "type": ["string", "null"] } } } }, "why": "x" }""");

        var warning = Assert.Single(run.Diagnostics);
        Assert.Equal(
            "annotations.sql:1:1: warning HAR4202: the results declared in the SQL (dir.list_members's haruspex.results, in schemas/apply-changes.results.json) agree with the inference, which already infers the results of dir.list_members. Remove the declaration.",
            warning.ToString());
        Assert.Empty(run.Expected().Overrides);
    }

    [Fact]
    public void A_declaration_the_inference_disagrees_with_is_an_error()
    {
        var run = Run(
            "dir.list_members",
            On("list_members"),
            results: """{ "results": { "rowset": { "type": "object", "properties": { "member_id": { "type": "integer" }, "name": { "type": "string" } } } }, "why": "x" }""");

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(
            ("HAR4201", "haruspex infers the results of dir.list_members, and the declaration in the SQL (dir.list_members's haruspex.results, in schemas/apply-changes.results.json) disagrees at results[0][].name: the inference says it may be null, the declaration that it is never null. A declaration is for results that can't be inferred; to correct inferred results, override a path under \"paths\"."),
            Only(run));
    }

    [Fact]
    public void A_declaration_in_the_sql_nothing_selected_uses_is_no_warning_since_the_database_declares_for_every_application()
    {
        var run = Run("dir.list_members", On());

        Assert.Empty(run.Diagnostics);
        Assert.Empty(run.Expected().Overrides);
    }

    [Fact]
    public void Paths_beside_results_the_sql_declares_are_an_error()
    {
        var run = Run("dir.apply_changes", On(), config: """ "procedures": { "dir.apply_changes": { "paths": { "results[0][].error": { "name": "ChangeError" } } } } """);

        var (code, message) = Only(run);
        Assert.Equal("HAR3014", code);
        Assert.Equal("\"paths\" can't be used with results declared in the SQL (haruspex.results on dir.apply_changes, at annotations.sql:1:1): the declared schema says it all, so put the detail there.", message);
    }

    [Fact]
    public void The_config_files_name_and_sets_name_results_the_sql_declares()
    {
        var doc = Run("dir.apply_changes", On(), config: """ "procedures": { "dir.apply_changes": { "name": "applyGroupChanges", "sets": ["changes"] } } """).Expected();

        var obj = Object(doc, "dir.apply_changes");
        Assert.Equal("applyGroupChanges", obj.Name);
        Assert.Equal("changes", Assert.Single(obj.Results!).Name);
    }

    // ---- declared twice ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_same_declaration_in_the_config_file_and_the_sql_stands()
    {
        var run = Run("dir.apply_changes", On(), config: $$""" "procedures": { "DIR.Apply_Changes": { {{ChangesInConfig}} } } """);

        Assert.Empty(run.Diagnostics);
        Assert.Equal(3, Row(run.Expected(), "dir.apply_changes").Fields.Count);
    }

    [Theory]
    [InlineData("\"add\", \"remove\"", "another why")]
    [InlineData("\"add\"", Why)]
    public void Declarations_in_the_config_file_and_the_sql_that_differ_are_an_error(string values, string why)
    {
        var config = $$"""
             "procedures": { "dir.apply_changes": {
               "results": { "rowset": { "type": "object", "properties": {
                 "member_id": { "type": "integer", "format": "int32" },
                 "action": { "enum": [{{values}}] },
                 "error": { "type": ["string", "null"] } } } },
               "why": "{{why}}" } }
            """;

        var run = Run("dir.apply_changes", On(), config: config);

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(
            ("HAR4114", "The results of dir.apply_changes are declared here, in schemas/apply-changes.results.json, and differently in the config file, at procedures[\"dir.apply_changes\"].results: declare them once, or make the two say the same, the same results and the same why."),
            Only(run));
    }

    // ---- what can't be read ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'FUNCTION', N'member_count';", "The results declared on dir.member_count aren't read: haruspex.results declares a procedure's results, so it goes on the procedure itself, and on nothing else.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'TABLE', N'member';", "The results declared on dir.member aren't read: haruspex.results declares a procedure's results, so it goes on the procedure itself, and on nothing else.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'PROCEDURE', N'reconcile', N'PARAMETER', N'@group';", "The results declared on dir.reconcile.@group aren't read: haruspex.results declares a procedure's results, so it goes on the procedure itself, and on nothing else.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir';", "The results declared on dir aren't read: haruspex.results declares a procedure's results, so it goes on the procedure itself, and on nothing else.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes;2';", "The results declared on dir.apply_changes;2 are passed over: the source doesn't define dir.apply_changes;2.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'PROCEDURE', N'nowhere';", "The results declared on dir.nowhere are passed over: the source doesn't define dir.nowhere.")]
    [InlineData("EXEC sp_updateextendedproperty N'haruspex.results', N'a.json', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';", "The results declared on dir.apply_changes are updated here, and what stands depends on the order the scripts run: declare them once, with sp_addextendedproperty.")]
    [InlineData("EXEC sp_dropextendedproperty N'haruspex.results', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';", "The results declared on dir.apply_changes are dropped here, and what stands depends on the order the scripts run: declare them once, with sp_addextendedproperty.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'#', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';", "The results of dir.apply_changes are declared by \"#\", which names no file: give the path of the file that declares them, relative to the config file's folder, before any #.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'#/apply_changes', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';", "The results of dir.apply_changes are declared by \"#/apply_changes\", which names no file: give the path of the file that declares them, relative to the config file's folder, before any #.")]
    [InlineData("EXEC sp_addextendedproperty N'haruspex.results', N'', N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';", "The results of dir.apply_changes are declared by no text: give the path of the file that declares them, relative to the config file's folder.")]
    public void What_cant_be_read_is_an_error(string annotation, string message)
    {
        var run = Run("dir.reconcile", annotation);

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(("HAR4115", message), Only(run));
    }

    [Fact]
    public void A_value_not_written_as_literal_text_is_an_error()
    {
        var run = Run("dir.reconcile", "DECLARE @file sql_variant = N'a.json';\nEXEC sp_addextendedproperty N'haruspex.results', @file, N'SCHEMA', N'dir', N'PROCEDURE', N'apply_changes';");

        Assert.IsType<Failed<IrDocument>>(run);
        var (code, message) = Only(run);
        Assert.Equal("HAR4115", code);
        Assert.StartsWith("The results declared on dir.apply_changes are passed over: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_numbered_procedures_group_is_refused_though_the_server_takes_it()
    {
        // The server takes the property on the group's name (observed in ClrResultsObservationTests), and the source defines only ;1.
        var run = Run("dir.reconcile", "CREATE PROCEDURE dir.numbered;1 AS SELECT 1 AS member_id;\nGO\n" + On("numbered"));

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(("HAR4115", "The results declared on dir.numbered aren't read: dir.numbered is a numbered procedure, and a property on its name is on the whole group, so it can't say which number's results it declares. Give the procedure a name of its own."), Only(run));
    }

    [Fact]
    public void A_procedure_with_another_number_beside_it_is_refused_as_a_numbered_one_is()
    {
        var run = Run("dir.reconcile", "CREATE PROCEDURE dir.numbered AS SELECT 1 AS member_id;\nGO\nCREATE PROCEDURE dir.numbered;2 AS SELECT 2 AS member_id;\nGO\n" + On("numbered"));

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Contains("is a numbered procedure, and a property on its name is on the whole group", Only(run).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_packages_numbered_procedures_group_is_refused_as_a_scripts_is()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/apply-changes.results.json", Changes);
        TestPackage.Write(
            Path.Combine(dir.Path, "dir.dacpac"),
            TestPackage.Procedure("dir", "numbered;1", "SELECT 1 AS member_id;").Replace("Name=\"[dir].[numbered;1]\"", "Name=\"[dir].[numbered]\"", StringComparison.Ordinal)
                + """<Element Type="SqlExtendedProperty" Name="[SqlProcedure].[dir].[numbered].[haruspex.results]"><Property Name="Value"><Value><![CDATA[N'schemas/apply-changes.results.json']]></Value></Property></Element>""");
        var package = SqlProject.LoadPackage(Path.Combine(dir.Path, "dir.dacpac"), []);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("{}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();

        var run = package.Infer([new("dir", "numbered")], config);

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Contains(run.Diagnostics, d => d.Code.ToString() == "HAR4115" && d.Message.Contains("is a numbered procedure", StringComparison.Ordinal));
    }

    [Fact]
    public void A_property_named_twice_is_an_error()
    {
        var run = Run("dir.reconcile", On() + "\n" + On(property: "HARUSPEX.Results"));

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(("HAR4115", "The results of dir.apply_changes are declared more than once, so which stands isn't known."), Only(run));
    }

    [Fact]
    public void A_url_is_refused()
    {
        var run = Run("dir.reconcile", On(file: "https://example.com/apply-changes.results.json"));

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal("HAR3112", Only(run).Code);
    }

    [Theory]
    [InlineData("//server/share/apply-changes.results.json")]
    [InlineData(@"\\server\share\apply-changes.results.json")]
    public void A_file_on_a_share_is_refused_and_never_looked_for(string file)
    {
        var run = Run("dir.reconcile", On(file: file));

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Equal(("HAR3112", $"refers to {file}, which names a share or a device: haruspex looks there only where the config file or the command line names it, so keep a copy with your own files and refer to that."), Only(run));
    }

    [Theory]
    [InlineData("\"//server/share/row.json\"", "results.rowset")]
    [InlineData("""{ "$ref": "//server/share/row.json" }""", "results.rowset.$ref")]
    public void A_schema_on_a_share_that_the_results_file_names_is_refused(string schema, string at)
    {
        var run = Run("dir.reconcile", On(), results: $$"""{ "results": { "rowset": {{schema}} }, "why": "x" }""");

        var found = Assert.Single(Assert.IsType<Failed<IrDocument>>(run).Diagnostics);
        Assert.Equal(("HAR3112", at), (found.Code.ToString(), Assert.IsType<JsonLocation>(found.At).Path));
        Assert.Contains("names a share or a device", found.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_is_an_error()
    {
        var run = Run("dir.reconcile", On(file: "schemas/none.results.json"));

        Assert.IsType<Failed<IrDocument>>(run);
        var (code, message) = Only(run);
        Assert.Equal("HAR3001", code);
        Assert.StartsWith("cannot read the schema schemas/none.results.json", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pointer_to_nothing_is_an_error()
    {
        var run = Run("dir.reconcile", On(file: "schemas/apply-changes.results.json#/nothing"));

        Assert.Equal("HAR3113", Only(run).Code);
    }

    [Theory]
    [InlineData("{ \"results\": \"none\" ", "HAR3002")]
    [InlineData("""{ "results": "none" }""", "HAR3011")]
    [InlineData("""{ "why": "x" }""", "HAR3012")]
    [InlineData("""{ "results": "none", "why": "x", "name": "applyChanges" }""", "HAR3004")]
    [InlineData("""{ "results": "none", "why": "x", "paths": {} }""", "HAR3004")]
    [InlineData("""{ "results": "none", "why": "x", "colour": "red" }""", "HAR3004")]
    [InlineData("""{ "results": "some", "why": "x" }""", "HAR3005")]
    [InlineData("""{ "results": { "rowset": { "type": "object", "properties": { "a": { "type": "object", "properties": {} } } } }, "why": "x" }""", "HAR3103")]
    [InlineData("""["results"]""", "HAR3005")]
    public void A_file_that_declares_no_results_is_an_error_in_the_file(string results, string code)
    {
        var run = Run("dir.reconcile", On(), results: results);

        Assert.IsType<Failed<IrDocument>>(run);
        Assert.Contains(run.Diagnostics, d => d.Code.ToString() == code && d.At is JsonLocation { File: var file } && file.EndsWith("apply-changes.results.json", StringComparison.Ordinal));
    }

    [Fact]
    public void A_setting_of_one_application_names_where_it_goes()
    {
        var run = Run("dir.reconcile", On(), results: """{ "results": "none", "why": "x", "sets": ["changes"] }""");

        Assert.Equal(
            ("HAR3004", "\"sets\" isn't read in a file of declared results: it is one application's, so give it in that application's haruspex.json, under procedures[\"dir.apply_changes\"]. The settings here are results, why."),
            Only(run));
    }

    [Fact]
    public void A_schema_keyword_not_checked_is_a_warning_and_the_declaration_stands()
    {
        var run = Run("dir.apply_changes", On(), results: """{ "results": { "rowset": { "type": "object", "properties": { "a": { "type": "string", "pattern": "^a" } } } }, "why": "x" }""");

        Assert.Equal("HAR3151", Only(run).Code);
        Assert.Equal(["a"], Row(run.Expected(), "dir.apply_changes").Fields.Select(f => f.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_declaration_of_never_null_says_nothing_of_a_call_that_declares_the_same_sets(bool annotated)
    {
        // The declaration says what a direct call returns. Held to a declaration, the callee may take a path no direct call takes, and send a NULL there
        // (observed: A_refused_set_sends_the_callee_down_a_path_no_direct_call_takes).
        var run = Run("dir.renamed", annotated ? On() : "", files: ("db/renamed.sql", """
            CREATE PROCEDURE dir.renamed AS
            EXEC dir.apply_changes N'x' WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NOT NULL));
            """));

        Assert.All(Row(run.Expected(), "dir.renamed").Fields, f => Assert.True(f.Nullable));
        Assert.Empty(run.Expected().Overrides);
    }

    [Theory]
    [InlineData("results of the callee", "dir.renamed", true)]
    [InlineData("results of the callee", "dir.plain", false)]
    [InlineData("results of the caller", "dir.direct", false)]
    public void A_set_of_a_call_that_is_not_read_is_sure_to_arrive_only_where_the_call_declares_none(string declared, string procedure, bool missing)
    {
        // A json, an xml or a sql_variant column may be declared a string, and a sql_variant any scalar; the server refuses each for a varchar, and a TRY may
        // take that error. So a declaration never makes a set held to WITH RESULT SETS certain. Without the clause nothing is refused.
        var config = declared == "results of the callee" ? "dir.apply_changes" : procedure;
        var run = Run(procedure, "", $$"""  "procedures": { "{{config}}": { {{ChangesInConfig}} } } """, files: ("db/calls.sql", """
            CREATE PROCEDURE dir.renamed AS EXEC dir.apply_changes N'x' WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NULL));
            GO
            CREATE PROCEDURE dir.plain AS EXEC dir.apply_changes N'x';
            GO
            CREATE PROCEDURE dir.direct AS EXEC (N'SELECT 1 AS member_id, ''add'' AS action, NULL AS error');
            """));

        Assert.DoesNotContain(run.Diagnostics, d => d.IsError);
        Assert.Equal(missing, Assert.Single(Object(run.Expected(), procedure).Results ?? []).MayBeMissing);
    }

    [Theory]
    [InlineData("""
        BEGIN TRY EXEC (N'SELECT 1 AS a, 2 AS b') WITH RESULT SETS ((x int NULL)); END TRY BEGIN CATCH PRINT 'x'; END CATCH;
        BEGIN TRY SELECT 1 AS a FOR JSON PATH; END TRY BEGIN CATCH PRINT 'x'; END CATCH;
        """)]
    [InlineData("""
        EXEC (N'BEGIN TRY EXEC (N''SELECT 1 AS a, 2 AS b'') WITH RESULT SETS ((x int NULL)); END TRY BEGIN CATCH PRINT 1; END CATCH;
        BEGIN TRY SELECT 1 AS a FOR JSON PATH; END TRY BEGIN CATCH PRINT 1; END CATCH;');
        """)]
    public void Declared_results_do_not_say_how_many_places_were_used(string body)
    {
        // Observed: Declared_results_say_what_arrives_and_not_the_places_used_before_it. The set refused in the callee used the one place, so both calls succeed with no set.
        const string document = """ { "procedures": { "dir.inner_sets": { "results": { "json": { "type": "array", "items": { "type": "object", "properties": { "a": { "type": "integer" } }, "required": ["a"] } } }, "why": "x" } } } """;
        var files = ("db/places.sql", $"""
            CREATE PROCEDURE dir.inner_sets AS
            {body}
            GO
            CREATE PROCEDURE dir.middle AS EXEC dir.inner_sets WITH RESULT SETS ((j nvarchar(max) NULL));
            GO
            CREATE PROCEDURE dir.outer_sets AS EXEC dir.middle WITH RESULT SETS ((j nvarchar(max) NULL), (k nvarchar(max) NULL));
            """);

        foreach (var procedure in new[] { "dir.middle", "dir.outer_sets" })
        {
            var run = Run(procedure, "", document.Trim()[1..^1], files: files);

            Assert.DoesNotContain(run.Diagnostics, d => d.IsError || d.Code.ToString() == "HAR2105");
            Assert.All(Object(run.Expected(), procedure).Results ?? [], r => Assert.True(r.MayBeMissing));
        }
    }

    [Theory]
    [InlineData("EXEC dir.apply_changes N'x'")]
    [InlineData("EXEC dir.middle")]
    [InlineData("EXEC dir.further")]
    public void Declared_results_say_nothing_of_a_call_that_declares_its_sets_however_far_out(string call)
    {
        // Both sets are declared never null, and the call declares one of another width: every call would fail if the declaration held here. It succeeds with no set
        // where the callee takes the error (observed: A_refused_set_sends_the_callee_down_a_path_no_direct_call_takes).
        const string twoSets = """
            { "results": [
              { "rowset": { "type": "object", "properties": { "a": { "type": "integer" }, "b": { "type": "integer" } } } },
              { "rowset": { "type": "object", "properties": { "v": { "type": "string" } } } } ], "why": "x" }
            """;
        foreach (var (declared, count) in new[] { ("(v varchar(10) NOT NULL)", 1), ("(v varchar(10) NOT NULL), (w varchar(10) NOT NULL)", 2) })
        {
            var run = Run("dir.renamed", "", $$"""  "procedures": { "dir.apply_changes": {{twoSets}} } """, files: ("db/renamed.sql", $"""
                CREATE PROCEDURE dir.middle AS EXEC dir.apply_changes N'x';
                GO
                CREATE PROCEDURE dir.further AS EXEC dir.middle;
                GO
                CREATE PROCEDURE dir.renamed AS {call} WITH RESULT SETS ({declared});
                """));

            var results = Object(run.Expected(), "dir.renamed").Results ?? [];
            Assert.Equal(count, results.Count);
            Assert.All(results, r => Assert.True(r.MayBeMissing));
            Assert.All(run.Expected().Types.Values.SelectMany(t => t.Fields), f => Assert.True(f.Nullable));
            Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2105");
            Assert.Contains("every call of it that haruspex reads is under WITH RESULT SETS or INSERT … EXEC", Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR4203").Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("dir.recursive")]
    [InlineData("dir.mutual")]
    [InlineData("dir.caller")]
    public void Declared_results_say_nothing_of_the_inner_call_where_a_procedure_calls_itself_under_a_declaration(string procedure)
    {
        // The inner call is held to a declaration, so what it runs may take a path no direct call takes
        // (observed: A_recursive_call_under_a_declaration_sends_the_callee_down_a_path_no_direct_call_takes).
        const string declared = "WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NULL))";
        var run = Run(procedure, "", $$"""  "procedures": { "dir.apply_changes": { {{ChangesInConfig}} } } """, files: ("db/recursive.sql", $"""
            CREATE PROCEDURE dir.recursive @n int AS IF @n = 0 EXEC dir.apply_changes N'x'; ELSE EXEC dir.recursive 0 {declared};
            GO
            CREATE PROCEDURE dir.mutual @n int AS IF @n = 0 EXEC dir.apply_changes N'x'; ELSE EXEC dir.other;
            GO
            CREATE PROCEDURE dir.other AS EXEC dir.mutual 0 {declared};
            GO
            CREATE PROCEDURE dir.caller AS EXEC dir.recursive 1;
            """));

        // The outer call is direct, so its set keeps its declared columns, and the inner call's may be null and may be missing.
        var document = run.Expected();
        Assert.True(Assert.Single(Object(document, procedure).Results!).MayBeMissing);
        var fields = document.Types.Values.SelectMany(t => t.Fields).ToList();
        Assert.Equal(["done", "error", "failure", "id"], fields.Where(f => f.Nullable).Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["action", "member_id"], fields.Where(f => !f.Nullable).Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal("dir.apply_changes", Assert.Single(document.Overrides).Via);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR4203");
    }

    [Theory]
    [InlineData("EXEC dir.apply_changes N'x' WITH RESULT SETS ((id int, done varchar(10), failure nvarchar(100))); RETURN; EXEC dir.apply_changes N'x';", "every call of it that haruspex reads is under WITH RESULT SETS or INSERT … EXEC")]
    [InlineData("EXEC (N'SELECT 1 AS a'); EXEC dir.apply_changes N'x';", "haruspex reads no call of it in what is selected")]
    public void An_unused_declaration_is_explained_by_the_calls_that_are_read(string body, string because)
    {
        var run = Run("dir.stops", "", $$"""  "procedures": { "dir.apply_changes": { {{ChangesInConfig}} } } """, files: ("db/stops.sql", $"CREATE PROCEDURE dir.stops AS {body}"));

        Assert.Contains(because, Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR4203").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declaration_that_one_direct_call_uses_is_used()
    {
        var run = Run("dir.both", "", $$"""  "procedures": { "dir.apply_changes": { {{ChangesInConfig}} } } """, files: ("db/both.sql", """
            CREATE PROCEDURE dir.both AS
            EXEC dir.apply_changes N'x';
            EXEC dir.apply_changes N'x' WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NOT NULL));
            """));

        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR4203");
        Assert.Equal(["error"], Row(run.Expected(), "dir.both").Fields.Where(f => f.Nullable).Select(f => f.Name));
        Assert.Equal("dir.apply_changes", Assert.Single(run.Expected().Overrides).Via);
    }

    [Fact]
    public void A_declaration_called_directly_where_the_results_can_t_be_listed_is_not_said_to_go_uncalled()
    {
        var run = Run("dir.unlisted", "", $$"""  "procedures": { "dir.apply_changes": { {{ChangesInConfig}} } } """, files: ("db/unlisted.sql", """
            CREATE PROCEDURE dir.unlisted AS EXEC dir.apply_changes N'x'; EXEC (N'SELECT 1 AS a');
            """));

        Assert.Contains("the results of what calls it can't be listed", Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR4203").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Declaring_the_caller_s_results_does_not_make_a_set_held_to_a_declaration_certain()
    {
        var run = Run("dir.renamed", "", $$"""  "procedures": { "dir.renamed": { {{ChangesInConfig}} } } """, files: ("db/renamed.sql", """
            CREATE PROCEDURE dir.renamed AS
            EXEC (N'SELECT 1, ''add'', NULL') WITH RESULT SETS ((member_id int NOT NULL, action varchar(10) NOT NULL, error nvarchar(100) NULL));
            """));

        Assert.Equal("HAR4201", Assert.Single(run.Diagnostics, d => d.IsError).Code.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_declaration_of_never_null_says_nothing_under_insert_exec_where_the_procedure_runs_dynamic_sql(bool annotated)
    {
        // An INSERT … EXEC may raise an error in the callee that no direct call raises, and its CATCH may send a NULL (observed:
        // An_error_only_insert_exec_raises_sends_the_catch_s_set_first).
        var run = Run("dir.stored", annotated ? On("dynamic") : "", files: ("db/stored.sql", """
            CREATE PROCEDURE dir.dynamic AS EXEC (N'SELECT 1, ''add'', NULL');
            GO
            CREATE PROCEDURE dir.renamed AS EXEC dir.dynamic WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NOT NULL));
            GO
            CREATE PROCEDURE dir.stored AS
            DECLARE @n TABLE (id int, done varchar(10), failure nvarchar(100));
            INSERT @n EXEC dir.renamed;
            SELECT n.id, n.done, n.failure FROM @n AS n;
            """));

        var row = Row(run.Expected(), "dir.stored");
        Assert.All(row.Fields, f => Assert.True(f.Nullable));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2105");
        Assert.Empty(run.Expected().Overrides);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void What_is_not_read_may_be_null_through_the_procedures_between_whatever_is_declared(int between, bool annotated)
    {
        // The callee isn't read, so its NULL may be one that a call's NOT NULL lets through, however many procedures pass its rows on. Its declaration changes nothing.
        var run = Run("dir.renamed", annotated ? On() : "", annotated ? "" : $$"""  "procedures": { "dir.apply_changes": { {{ChangesInConfig}} } } """, files: ("db/renamed.sql", $"""
            CREATE PROCEDURE dir.middle_1 AS EXEC dir.apply_changes N'x';
            GO
            CREATE PROCEDURE dir.middle_2 AS EXEC dir.middle_1;
            GO
            CREATE PROCEDURE dir.renamed AS
            EXEC dir.middle_{between} WITH RESULT SETS ((id int NOT NULL, done varchar(10) NOT NULL, failure nvarchar(100) NOT NULL));
            """));

        Assert.All(Row(run.Expected(), "dir.renamed").Fields, f => Assert.Equal(IrNullRule.ComputedAgain, Assert.Single(f.NullableBecause).Rule));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2104");
    }
}
