using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>haruspex generate</c> with <c>"types"</c> in <c>"emit"</c> writes the module of plain types, alone, beside a schema module and
/// split, and <c>check</c> then passes; and the functions, which need a schema module, are refused over it. Every test runs on real
/// temporary folders: an invented library of two schemas.
/// </summary>
public class TypesGenerateTests
{
    private const string Tables = """
        CREATE SCHEMA lending;
        GO
        CREATE SCHEMA desk;
        GO
        CREATE TABLE lending.loans (loan_id int NOT NULL PRIMARY KEY, due datetime2(0) NOT NULL);
        CREATE TABLE desk.clerks (clerk_id int NOT NULL PRIMARY KEY, login varchar(30) NOT NULL);
        """;

    private const string Procedures = """
        CREATE PROCEDURE lending.list_loans AS SELECT l.loan_id, l.due FROM lending.loans AS l;
        GO
        CREATE PROCEDURE desk.list_clerks AS SELECT c.clerk_id, c.login FROM desk.clerks AS c;
        """;

    private static TempDirectory Library(string emit, string more = "")
    {
        var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/procedures.sql", Procedures);
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "out", "emit": {{emit}},{{more}} "schemas": { "lending": { "include": ["*"] }, "desk": { "include": ["*"] } } }""");
        return folder;
    }

    private static (int ExitCode, string Said) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(output.ToString() + error, folder.Path));
    }

    private static string Out(TempDirectory folder, string name) => File.ReadAllText(Path.Combine(folder.Path, "out", name));

    private static IEnumerable<string> Written(TempDirectory folder) =>
        Directory.GetFiles(Path.Combine(folder.Path, "out")).Select(f => Path.GetFileName(f)).Where(f => f.EndsWith(".ts", StringComparison.Ordinal)).Order(StringComparer.Ordinal);

    [Theory]
    [InlineData("""["types"]""", new[] { "haruspex.types.ts" })]
    [InlineData("""["types", "mapping"]""", new[] { "haruspex.mapping.ts", "haruspex.types.ts" })]
    [InlineData("""["zod", "types", "mssql"]""", new[] { "haruspex.mssql.ts", "haruspex.types.ts", "haruspex.zod.ts" })]
    [InlineData("""["types", "valibot", "mssql"]""", new[] { "haruspex.mssql.ts", "haruspex.types.ts", "haruspex.valibot.ts" })]
    public void Generate_writes_the_plain_types_alone_or_beside_a_schema_module(string emit, string[] files)
    {
        using var folder = Library(emit);

        var (exitCode, said) = Run(folder, "generate");

        Assert.True(exitCode == 0, said);
        Assert.Equal(files, Written(folder));
        var types = Out(folder, HaruspexCli.TypesFileName);
        Assert.Contains("export interface ListLoansRow {\n  loan_id: number\n  due: Date\n}\n", types, StringComparison.Ordinal);
        Assert.DoesNotContain("import", types, StringComparison.Ordinal);
        if (files.Contains(HaruspexCli.MssqlFileName))
            Assert.DoesNotContain(".types.js", Out(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
        var (checkCode, checkSaid) = Run(folder, "check");
        Assert.True(checkCode == 0, checkSaid);
    }

    [Fact]
    public void Split_output_writes_a_file_of_plain_types_each()
    {
        using var folder = Library("""["types"]""", """ "split": "schema",""");

        var (exitCode, said) = Run(folder, "generate");

        Assert.True(exitCode == 0, said);
        Assert.Equal(["desk.types.ts", "lending.types.ts"], Written(folder));
        Assert.Contains("export type ListClerks = ListClerksRow[]", Out(folder, "desk.types.ts"), StringComparison.Ordinal);
        var (checkCode, checkSaid) = Run(folder, "check");
        Assert.True(checkCode == 0, checkSaid);
    }

    [Fact]
    public void The_functions_over_the_plain_types_alone_are_refused_saying_that_types_check_nothing()
    {
        using var folder = Library("""["types", "mssql"]""");

        var (exitCode, said) = Run(folder, "generate");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("error HAR3012", said, StringComparison.Ordinal);
        Assert.Contains("\"types\" has none", said, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(folder.Path, "out")));
    }
}
