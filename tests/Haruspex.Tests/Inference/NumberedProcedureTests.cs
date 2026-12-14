using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.Tests.Cli;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Number 1 of a numbered procedure is the procedure, and no other number is ever taken for it
/// (docs/decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md). What the server does with each number is observed in
/// <c>NumberedProcedureObservationTests</c>.
/// </summary>
public class NumberedProcedureTests
{
    private const string One = "CREATE PROCEDURE dbo.count_kites AS SELECT 1 AS one;";
    private const string Two = "CREATE PROCEDURE dbo.count_kites;2 @colour nvarchar(20) AS SELECT N'2' AS two;";
    private const string NotRead = "dbo.count_kites;2 isn't read: haruspex reads only number 1 of a numbered procedure, the one a call of dbo.count_kites runs. Give it a name of its own.";
    private const string NoOne = " The source doesn't define number 1, so nothing is known of dbo.count_kites, and it has no function.";

    private static readonly ObjectName CountKites = new("dbo", "count_kites");

    /// <summary>The project of a folder of scripts, each of <paramref name="files"/> a file, its batches parted by GO.</summary>
    private static SqlProject Load(params string[] files)
    {
        using var folder = new TempDirectory();
        for (var i = 0; i < files.Length; i++)
            folder.File($"f{i}.sql", files[i]);
        return SqlProject.Load(folder.Path);
    }

    private static string Go(params string[] batches) => string.Join("\nGO\n", batches);

    /// <summary>The columns of the one result set of <paramref name="name"/>, with everything inferred without an unknown.</summary>
    private static IEnumerable<string?> Columns(SqlProject project, string name)
    {
        var doc = project.Infer([new ObjectName("dbo", name)]).Expected();
        Assert.Empty(doc.Unknowns);
        return Fields(doc, Assert.Single(Object(doc, $"dbo.{name}").Results ?? []).Type).Select(f => f.Name);
    }

    private static IEnumerable<string> Warnings(SqlProject project) =>
        project.Diagnostics.Select(d => $"{d.Code.Severity} {d.Code}: {d.Message}");

    // ---- which definition is the procedure ---------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.count_kites;1 AS SELECT 1 AS one;")]
    [InlineData("CREATE PROCEDURE dbo.count_kites ; 01 AS SELECT 1 AS one;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.count_kites;1 AS SELECT 1 AS one;")]
    [InlineData("ALTER PROCEDURE dbo.count_kites;1 AS SELECT 1 AS one;")]
    public void Number_1_alone_is_the_procedure_and_nothing_is_said_of_it(string definition)
    {
        var project = Load(definition);

        Assert.Empty(project.Diagnostics);
        Assert.Equal(["one"], Columns(project, "count_kites"));
    }

    [Theory]
    [InlineData("CREATE PROCEDURE", "2")]
    [InlineData("CREATE OR ALTER PROCEDURE", "2")]
    [InlineData("ALTER PROCEDURE", "2")]
    [InlineData("CREATE PROCEDURE", "10")]
    [InlineData("CREATE PROCEDURE", "0")]
    [InlineData("CREATE PROCEDURE", "32768")]
    public void Another_number_alone_is_no_procedure_and_a_warning_says_why(string how, string number)
    {
        var project = Load($"{how} dbo.count_kites;{number} AS SELECT 2 AS two;");

        Assert.DoesNotContain(CountKites, project.Procedures);
        Assert.Equal(["Warning HAR1025: " + NotRead.Replace(";2", ";" + number, StringComparison.Ordinal) + NoOne], Warnings(project));
        Assert.Equal("f0.sql:1:1", project.Diagnostics[0].At?.ToString());
    }

    [Theory]
    [InlineData("CREATE PROCEDURE")]
    [InlineData("CREATE OR ALTER PROCEDURE")]
    [InlineData("ALTER PROCEDURE")]
    public void Beside_number_1_another_is_passed_over_whatever_defines_it_and_wherever_it_is(string how)
    {
        var other = $"{how} dbo.count_kites;2 AS SELECT 2 AS two;";
        foreach (var project in new[] { Load(Go(One, other)), Load(Go(other, One)), Load(One, other), Load(other, One) })
        {
            Assert.Equal(["Warning HAR1025: " + NotRead], Warnings(project));
            Assert.Equal(["one"], Columns(project, "count_kites"));
        }
    }

    [Fact]
    public void Each_other_number_is_said_once_where_it_is_defined()
    {
        var project = Load(Go(One, Two, "CREATE PROCEDURE dbo.COUNT_kites;3 AS SELECT 3 AS three;"));

        Assert.Equal(
            ["f0.sql:3:1 dbo.count_kites;2 isn't read", "f0.sql:5:1 dbo.COUNT_kites;3 isn't read"],
            project.Diagnostics.Select(d => $"{d.At} {d.Message[..d.Message.IndexOf(':', StringComparison.Ordinal)]}"));
    }

    [Fact]
    public void A_group_dropped_and_followed_by_number_2_alone_is_no_procedure()
    {
        var project = Load(Go(One, "DROP PROCEDURE dbo.count_kites;", Two));

        Assert.DoesNotContain(CountKites, project.Procedures);
        Assert.Equal(["Warning HAR1025: " + NotRead + NoOne], Warnings(project));
    }

    [Theory]
    [InlineData("ALTER PROCEDURE dbo.count_kites AS SELECT 1 AS one;")]
    [InlineData("ALTER PROCEDURE dbo.count_kites;1 AS SELECT 1 AS one;")]
    public void Number_1_that_only_an_alter_gives_is_defined_and_the_warning_does_not_say_otherwise(string alter)
    {
        var project = Load(alter, Two);

        Assert.Equal(["Warning HAR1025: " + NotRead], Warnings(project));
        Assert.Equal(["one"], Columns(project, "count_kites"));
    }

    [Fact]
    public void Number_1_defined_twice_is_still_an_error()
    {
        var project = Load(One, "CREATE PROCEDURE dbo.count_kites;1 AS SELECT 1 AS again;");

        Assert.Equal("HAR1002", Assert.Single(project.Diagnostics).Code.ToString());
    }

    [Fact]
    public void A_name_that_holds_a_semicolon_is_a_procedure_of_its_own()
    {
        var project = Load(Go("CREATE PROCEDURE dbo.[kites;2] AS SELECT 2 AS two;", "CREATE PROCEDURE dbo.p AS EXEC dbo.[kites;2];"));

        Assert.Empty(project.Diagnostics);
        Assert.Equal(["two"], Columns(project, "kites;2"));
        Assert.Equal(["two"], Columns(project, "p"));
    }

    /// <summary>The least value <c>dbo.p</c>'s column <c>tails</c> is said to hold.</summary>
    private static string? Least(SqlProject project) =>
        Assert.IsType<IrScalar>(Field(project.Infer([new ObjectName("dbo", "p")]).Expected(), "tails").Type).Facets?.Min?.Value;

    [Fact]
    public void What_the_body_of_another_number_does_to_a_table_still_weakens_its_claims()
    {
        // Number 2 runs whenever it is called, so a check it turns off isn't trusted, though it isn't read as a procedure.
        const string Table = "CREATE TABLE dbo.kite (tails int NOT NULL CONSTRAINT ck_tails CHECK (tails > 0));";
        const string Reads = "CREATE PROCEDURE dbo.p AS SELECT tails FROM dbo.kite;";

        Assert.Equal("0", Least(Load(Go(Table, Reads, One))));
        Assert.Equal("-2147483648", Least(Load(Go(Table, Reads, One, "CREATE PROCEDURE dbo.count_kites;2 AS ALTER TABLE dbo.kite NOCHECK CONSTRAINT ck_tails;"))));
    }

    // ---- calls -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EXEC dbo.count_kites;")]
    [InlineData("EXEC dbo.count_kites;1;")]
    [InlineData("EXEC count_kites;01;")]
    public void A_call_of_number_1_gives_its_results_whatever_else_the_group_holds(string call)
    {
        Assert.Equal(["one"], Columns(Load(Go(One, $"CREATE PROCEDURE dbo.p AS {call}")), "p"));
        Assert.Equal(["one"], Columns(Load(Go(One, Two, $"CREATE PROCEDURE dbo.p AS {call}")), "p"));
    }

    [Theory]
    [InlineData("EXEC dbo.count_kites;2;")]
    [InlineData("EXEC count_kites;2;")]
    [InlineData("DECLARE @r int; EXEC @r = dbo.count_kites;2;")]
    [InlineData("CREATE TABLE #t (n int); INSERT INTO #t EXEC dbo.count_kites;2; SELECT n FROM #t;")]
    [InlineData("EXEC dbo.count_kites;0;")]
    public void A_call_of_another_number_is_unknown_and_says_which(string call)
    {
        foreach (var project in new[] { Load(Go(One, $"CREATE PROCEDURE dbo.p AS {call}")), Load(Go(One, Two, $"CREATE PROCEDURE dbo.p AS {call}")), Load(Go(Two, $"CREATE PROCEDURE dbo.p AS {call}")) })
        {
            var doc = project.Infer([new ObjectName("dbo", "p")]).Expected();

            var unknown = doc.Unknowns[0];
            Assert.Equal(IrUnknownReason.MissingProcedure, unknown.Reason);
            Assert.Matches("runs number [02] of the numbered procedure (dbo\\.)?count_kites, and haruspex reads only number 1 of one", unknown.Detail);
        }
    }

    [Fact]
    public void Sp_executesql_by_another_number_is_dynamic_sql_as_it_is_by_none()
    {
        // The server runs the text whatever the number (Sp_executesql_by_any_number_runs_the_text_and_another_of_the_server_s_procedures_has_no_number_2).
        static IrUnknownReason Reason(string call) =>
            Assert.Single(Load($"CREATE PROCEDURE dbo.p AS {call}").Infer([new ObjectName("dbo", "p")]).Expected().Unknowns).Reason;

        Assert.Equal(IrUnknownReason.DynamicSql, Reason("EXEC sp_executesql N'SELECT 1 AS n;';"));
        Assert.Equal(IrUnknownReason.DynamicSql, Reason("EXEC sp_executesql;2 N'SELECT 1 AS n;';"));
    }

    [Fact]
    public void A_call_of_the_procedure_finds_none_where_the_source_holds_only_another_number()
    {
        var doc = Load(Go(Two, "CREATE PROCEDURE dbo.p AS EXEC dbo.count_kites;")).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Contains("which is not a procedure of the project", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_passed_to_another_number_takes_nothing_from_what_number_1_reads()
    {
        const string Reads = "CREATE PROCEDURE dbo.count_kites @doc nvarchar(max) AS SELECT v.colour FROM OPENJSON(@doc) WITH (colour nvarchar(20) 'strict $.colour') AS v;";
        static IrParameter Doc(string call) =>
            Assert.Single(Object(Load(Go(Reads, $"CREATE PROCEDURE dbo.p @doc nvarchar(max) AS EXEC dbo.count_kites{call} @doc;")).Infer([new ObjectName("dbo", "p")]).Expected(), "dbo.p").Parameters);

        Assert.NotNull(Doc("").InferredContent);
        Assert.NotNull(Doc(";1").InferredContent);
        Assert.Null(Doc(";2").InferredContent);
    }

    [Fact]
    public void Results_declared_for_the_procedure_are_not_taken_for_another_number_s()
    {
        const string Dynamic = "CREATE PROCEDURE dbo.count_kites @sql nvarchar(max) AS EXEC sp_executesql @sql;";
        const string Declared = """
            { "procedures": { "dbo.count_kites": { "why": "its SQL is built as it runs",
              "results": { "rowset": { "type": "object", "properties": { "tails": { "type": "integer", "format": "int32" } } } } } } }
            """;
        using var folder = new TempDirectory();
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes(Declared), Path.Combine(folder.Path, "haruspex.json"), folder.Path).Expected();
        IrObject Caller(string call) =>
            Object(Load(Go(Dynamic, $"CREATE PROCEDURE dbo.p AS {call}")).Infer([new ObjectName("dbo", "p")], config).Expected(), "dbo.p");

        Assert.NotNull(Caller("EXEC dbo.count_kites N'';").Results);
        Assert.NotNull(Caller("EXEC dbo.count_kites;1 N'';").Results);
        Assert.Null(Caller("EXEC dbo.count_kites;2 N'';").Results);
    }

    [Fact]
    public void Result_sets_given_on_a_call_of_another_number_are_the_call_s() =>
        Assert.Equal(["tails"], Columns(Load(Go(One, Two, "CREATE PROCEDURE dbo.p AS EXEC dbo.count_kites;2 WITH RESULT SETS ((tails int NOT NULL));")), "p"));

    // ---- the command line --------------------------------------------------------------------------------------------

    [Fact]
    public void A_query_file_s_call_of_another_number_is_unknown_and_of_number_1_is_typed()
    {
        var (_, number1, error1) = Generate([One, Two], "EXEC dbo.count_kites;1;");
        var (_, number2, error2) = Generate([One, Two], "EXEC dbo.count_kites;2;");

        Assert.Contains("one: ", number1, StringComparison.Ordinal);
        Assert.DoesNotContain("runs number 2", error1, StringComparison.Ordinal);
        Assert.DoesNotContain("one: ", number2, StringComparison.Ordinal);
        Assert.Contains("runs number 2 of the numbered procedure dbo.count_kites", error2, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_chosen_by_name_that_only_another_number_defines_is_refused_with_the_warning_beside_it()
    {
        var (exit, _, error) = Generate([Two, "CREATE PROCEDURE dbo.p AS SELECT 1 AS n;"], query: null);

        Assert.Equal(2, exit);
        Assert.Contains("HAR1025", error, StringComparison.Ordinal);
        Assert.Contains("HAR4002", error, StringComparison.Ordinal);
    }

    /// <summary><c>generate</c> of <c>dbo.count_kites</c>, or of one query file alone: its exit code, the module it wrote, and what it said.</summary>
    private static (int Exit, string Module, string Error) Generate(string[] scripts, string? query)
    {
        using var folder = new TempDirectory();
        for (var i = 0; i < scripts.Length; i++)
            folder.File($"db/f{i}.sql", scripts[i]);
        if (query is not null)
            folder.File("sql/kites.sql", query);
        var chosen = query is null ? "\"schemas\": { \"dbo\": { \"include\": [\"count_kites\"] } }" : "\"queries\": \"sql\"";
        folder.File("haruspex.json", $"{{ \"source\": \"db\", \"out\": \"out\", {chosen} }}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = HaruspexCli.Run(["generate", "--verbose"], output, error, folder.Path, FixedBuild.Terminal);
        var written = Path.Combine(folder.Path, "out");
        return (exit, Directory.Exists(written) ? string.Concat(Directory.GetFiles(written, "*.ts", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText)) : "", error.ToString());
    }

    // ---- packages ----------------------------------------------------------------------------------------------------

    /// <summary>A number of <c>dbo.count_kites</c> as a build and an extract write it: an element of its own, named after the group's.</summary>
    private static string Numbered(int number, string body) =>
        TestPackage.Procedure("dbo", $"count_kites;{number}", body)
            .Replace($"Name=\"[dbo].[count_kites;{number}]\"", $"Name=\"[dbo].[count_kites].[{number}]\"", StringComparison.Ordinal)
            .Replace("<Annotation ", "<Relationship Name=\"ParentProc\"><Entry><References Name=\"[dbo].[count_kites]\" /></Entry></Relationship><Annotation ", StringComparison.Ordinal);

    /// <summary>An element with no text, as an extract writes an encrypted procedure, and (without <paramref name="property"/>) an encrypted number of one that isn't.</summary>
    private static string Sealed(string name, string property = "") =>
        $"""<Element Type="SqlProcedure" Name="{name}">{property}</Element>""";

    private const string Encrypted = """<Property Name="IsEncrypted" Value="True" />""";

    private static SqlProject Package(string elements) => Package(elements, path => SqlProject.LoadPackage(path, []));

    private static T Package<T>(string elements, Func<string, T> read)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "kites.dacpac");
        TestPackage.Write(path, elements);
        return read(path);
    }

    [Fact]
    public void A_package_s_other_numbers_are_passed_over_as_a_script_s_are()
    {
        var project = Package(TestPackage.Procedure("dbo", "count_kites", "SELECT 1 AS one;") + Numbered(2, "SELECT 2 AS two;") + TestPackage.Procedure("dbo", "p", "EXEC dbo.count_kites;2;"));

        Assert.Equal(["Warning HAR1025: " + NotRead], Warnings(project));
        Assert.Equal("kites.dacpac/[dbo].[count_kites].[2]:1:1", project.Diagnostics[0].At?.ToString());
        Assert.Equal(["one"], Columns(project, "count_kites"));
        Assert.Contains("runs number 2 of", Assert.Single(project.Infer([new ObjectName("dbo", "p")]).Expected().Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_body_of_a_package_s_other_number_does_to_a_table_still_weakens_its_claims()
    {
        var kites = TestPackage.Table("dbo", "kite", "tails int")[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>"
            + TestPackage.Check("dbo", "kite", "[tails] > 0")
            + TestPackage.Procedure("dbo", "p", "SELECT tails FROM dbo.kite;") + TestPackage.Procedure("dbo", "count_kites", "SELECT 1 AS one;");

        Assert.Equal("0", Least(Package(kites)));
        Assert.Equal("-2147483648", Least(Package(kites + Numbered(2, "ALTER TABLE dbo.kite NOCHECK CONSTRAINT ALL;"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData(Encrypted)]
    public void A_package_s_number_without_text_is_known_by_its_name(string property)
    {
        var project = Package(TestPackage.Procedure("dbo", "count_kites", "SELECT 1 AS one;") + Sealed("[dbo].[count_kites].[2]", property));

        Assert.Equal(["Warning HAR1025: " + NotRead], Warnings(project));
        Assert.Equal(["one"], Columns(project, "count_kites"));
    }

    [Fact]
    public void An_extract_whose_numbers_are_all_encrypted_keeps_number_1_alone()
    {
        var read = Package(Sealed("[dbo].[count_kites]", Encrypted) + Sealed("[dbo].[count_kites].[2]", Encrypted), path => DacpacReader.Read(path));

        Assert.Equal(NotRead, Assert.Single(read.Diagnostics).Message);
        Assert.IsType<EncryptedBody>(read.Model.FindProcedure(CountKites)?.Body);
    }

    [Fact]
    public void A_package_of_master_says_nothing_of_the_numbers_it_holds()
    {
        using var folder = new TempDirectory();
        TestPackage.Write(Path.Combine(folder.Path, "master.dacpac"), TestPackage.Procedure("dbo", "count_kites", "SELECT 1 AS one;") + Numbered(2, "SELECT 2 AS two;"));
        TestPackage.Write(Path.Combine(folder.Path, "kites.dacpac"), TestPackage.Procedure("dbo", "p", "SELECT 1 AS n;"), references: new TestPackage.Reference("master.dacpac", "master"));

        Assert.Empty(SqlProject.LoadPackage(Path.Combine(folder.Path, "kites.dacpac"), []).Diagnostics);
    }

    // ---- projects ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ALTER PROCEDURE")]
    [InlineData("CREATE PROCEDURE")]
    [InlineData("CREATE OR ALTER PROCEDURE")]
    public void A_deployment_script_that_defines_another_number_leaves_the_procedure_as_the_model_has_it(string how)
    {
        using var folder = new TempDirectory();
        folder.File("a.sql", One);
        folder.File("post.sql", $"{how} dbo.count_kites;2 AS SELECT 2 AS two;");
        folder.File("kites.sqlproj", """
            <Project Sdk="Microsoft.Build.Sql/2.3.0">
              <PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>
              <ItemGroup><PostDeploy Include="post.sql" /></ItemGroup>
            </Project>
            """);
        var project = SqlProject.LoadProject(Path.Combine(folder.Path, "kites.sqlproj"), []);

        Assert.Equal(["Warning HAR1025: " + NotRead], Warnings(project));
        Assert.Equal(["one"], Columns(project, "count_kites"));
    }

    [Fact]
    public void A_project_says_nothing_of_the_numbers_of_another_database_it_refers_to()
    {
        static string Sdk(string items) => $"""
            <Project Sdk="Microsoft.Build.Sql/2.3.0">
              <PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>
              {items}
            </Project>
            """;
        using var folder = new TempDirectory();
        folder.File("shed/kites.sql", Go(One, Two));
        folder.File("shed/kite.sql", "CREATE TABLE dbo.kite (tails int NOT NULL);");
        folder.File("shed/shed.sqlproj", Sdk(""));
        folder.File("shop/p.sql", "CREATE PROCEDURE dbo.p AS SELECT k.tails FROM shed.dbo.kite AS k;");
        folder.File("shop/shop.sqlproj", Sdk("""<ItemGroup><ProjectReference Include="../shed/shed.sqlproj" DatabaseVariableLiteralValue="shed" /></ItemGroup>"""));

        var project = SqlProject.LoadProject(Path.Combine(folder.Path, "shop/shop.sqlproj"), []);

        // The other database was read, since its table types the column.
        Assert.Empty(project.Diagnostics);
        Assert.Equal(["tails"], Columns(project, "p"));
    }

    // ---- what is set on the group's name -----------------------------------------------------------------------------

    [Fact]
    public void A_group_is_numbered_where_a_number_of_it_was_passed_over()
    {
        // So results declared on its name in the SQL are refused (HAR4115): the property is on every number of it.
        static bool? Numbered(params string[] files)
        {
            using var folder = new TempDirectory();
            for (var i = 0; i < files.Length; i++)
                folder.File($"f{i}.sql", files[i]);
            return SqlScriptFolder.Read(folder.Path).Model.FindProcedure(CountKites)?.Numbered;
        }

        Assert.False(Numbered(One));
        Assert.True(Numbered(One, Two));
        Assert.True(Numbered(Two.Replace("count_kites", "COUNT_KITES", StringComparison.Ordinal), One));
    }
}
