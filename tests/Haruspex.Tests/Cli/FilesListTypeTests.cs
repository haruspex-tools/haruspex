using Haruspex.Cli;
using Haruspex.Schemas;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Haruspex.Tests.Cli;

/// <summary>
/// What <see cref="FilesList"/> and <see cref="OutputPath"/> let be built
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md). A list the schema refuses, and one it
/// allows that the list's reader would read otherwise (out of order), either doesn't compile or is refused as it is built, so the
/// check when the file is written (decision 0164) has nothing left to find; it stays, as the backstop for a rule the types miss
/// (<c>OwnSchemasTests</c>).
/// </summary>
public class FilesListTypeTests
{
    /// <summary>The assemblies the test runs with, so a snippet sees the command's types as this test does.</summary>
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(OutputList).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Haruspex.Collections.EquatableArray<>).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Haruspex.Diagnostics.Diagnostic).Assembly.Location),
    ];

    /// <summary>
    /// The snippets are compiled, not run: each is a use the types are meant to make impossible, and a test can only show that by
    /// asking the compiler, since code that doesn't compile can't be in a test. Each row expects its own error code, so a snippet
    /// that fails for another reason (a typo) fails the test instead of passing it.
    /// </summary>
    public static TheoryData<string, string, string> RefusedByTheCompiler() => new()
    {
        { "a list of strings, unchecked and in any order", """OutputList.Text(["b.ts", "a.ts"]);""", "CS9174" },
        { "a list made without its factory", """new FilesList([]);""", "CS1729" },
        { "a path made without its factory", """new OutputPath("");""", "CS1729" },
        { "a string where a path goes", """FilesList.Of(["a.ts"]);""", "CS0029" },
        { "an about of the caller's", """OutputList.Text(FilesList.Of([]), "");""", "CS1501" },
        { "a list changed after it is built", """var l = FilesList.Of([]); l.Files = [];""", "CS0200" },
    };

    [Fact]
    public void A_list_built_from_its_parts_compiles() =>
        Assert.Empty(Errors("""OutputList.Text(FilesList.Of([OutputPath.Of("a.ts")]));"""));

    [Theory]
    [MemberData(nameof(RefusedByTheCompiler))]
    public void A_list_the_schema_or_the_reader_refuses_fails_to_compile(string what, string code, string error)
    {
        var errors = Errors(code);
        Assert.True(errors.Any(e => e.Contains(error, StringComparison.Ordinal)), $"{what}: expected {error}, got\n{string.Join("\n", errors)}");
    }

    /// <summary>Paths the schema refuses, one way each: every one is refused as it is built.</summary>
    public static TheoryData<string> PathsGenerateNeverWrites() =>
    [
        "", "/etc/passwd", "../out.ts", "sub/../../out.ts", "sub/..", "a//b.ts", "a/", "./a.ts", "sub/./a.ts", ".", "..", "a\\b.ts",
        "C:/a.ts", "C:a.ts", "café.ts", "\u212A" + "iln.ts", "a b.ts", "a.ts\n", "\na.ts", "a.ts\t",
    ];

    /// <summary>Paths the schema allows, some of them close to one it refuses: every one can be built.</summary>
    public static TheoryData<string> PathsGenerateMayWrite() =>
    [
        "a.ts", "haruspex.ir.json", "sub/b.ts", "a-b_c.d.ts", "..a", "a..", ".hidden", "a.", "...", "sub/...b/c", "A1", "a/b/c/d.ts",
    ];

    [Theory]
    [MemberData(nameof(PathsGenerateNeverWrites))]
    public void A_path_generate_never_writes_is_refused_as_it_is_built(string path) =>
        Assert.Throws<ArgumentException>(() => OutputPath.Of(path));

    /// <summary>
    /// The type and the schema say the same of every path, each way: what one refuses the other refuses, and what one allows the
    /// other allows. So a path the type refuses at run time is a list the schema would refuse, and HAR6045 is the true report.
    /// </summary>
    [Theory]
    [MemberData(nameof(PathsGenerateNeverWrites))]
    [MemberData(nameof(PathsGenerateMayWrite))]
    public void The_type_and_the_schema_agree_on_every_path(string path)
    {
        var text = $$"""{ "about": "x", "files": [{{System.Text.Json.JsonSerializer.Serialize(path)}}] }""";
        var schemaAllows = HaruspexSchema.FileList.Check(text) is Conformant;
        Assert.True(schemaAllows == (OutputPath.Refusal(path) is null), $"\"{path}\": the schema {(schemaAllows ? "allows" : "refuses")} it, the type {(OutputPath.Refusal(path) is { } why ? $"refuses it: {why}" : "allows it")}.");
    }

    /// <summary>Two paths are equal when their text is, ordinally: a path differing only in case is another file where case counts.</summary>
    [Fact]
    public void An_output_paths_equality_keeps_the_laws() =>
        EqualityLaws.Hold([OutputPath.Of("a.ts"), OutputPath.Of("a.ts"), OutputPath.Of("A.ts"), OutputPath.Of("sub/a.ts"), OutputPath.Of("sub/a.ts")]);

    [Fact]
    public void A_null_path_is_refused_as_the_list_is_built() =>
        Assert.Throws<ArgumentException>(() => FilesList.Of([OutputPath.Of("a.ts"), null!]));

    [Fact]
    public void A_list_is_sorted_and_each_path_once_however_it_is_given()
    {
        string[] given = ["z.ts", "a.ts", "z.ts", "sub/b.ts", "Z.ts"];
        var list = FilesList.Of(given.Select(OutputPath.Of));
        Assert.Equal(["Z.ts", "a.ts", "sub/b.ts", "z.ts"], list.Files.Select(p => p.Text));
        Assert.IsType<Conformant>(HaruspexSchema.FileList.Check(OutputList.Text(list)));
    }

    /// <summary>
    /// A run's path that isn't one generate writes is a fault in haruspex: no input reaches it, since decision 0074 holds a
    /// module's names to the same characters, so it is reported as a file that would break its schema, with exit 3, rather than
    /// ending the run with an exception.
    /// </summary>
    [Fact]
    public void A_path_a_run_would_list_that_generate_never_writes_is_reported_as_a_fault_in_haruspex()
    {
        var outcome = OutputList.Of(["a.ts", "../b.ts"], "out/haruspex.files.json", "The list isn't written.");

        var failed = Assert.IsType<Haruspex.Diagnostics.Failed<FilesList>>(outcome);
        var fault = Assert.Single(failed.Diagnostics);
        Assert.Equal(CliCodes.NotConformant, fault.Code);
        Assert.Equal(HaruspexCli.ExitCodes.Internal, ModuleRun.ExitCode([fault]));
        Assert.Equal(
            "out/haruspex.files.json: error HAR6045: it would name \"../b.ts\", which climbs out of the output folder, a path its schema, schemas/haruspex.files.schema.json, refuses. The list isn't written. This is a fault in haruspex, not in its input: please report it, with the command that was run.",
            fault.ToString());
    }

    [Fact]
    public void A_run_s_paths_make_the_list_sorted_and_each_once()
    {
        var outcome = OutputList.Of(["b.ts", "haruspex.ir.json", "a.ts", "b.ts"], "out/haruspex.files.json", "The list isn't written.");

        var built = Assert.IsType<Haruspex.Diagnostics.Succeeded<FilesList>>(outcome);
        Assert.Equal(["a.ts", "b.ts", "haruspex.ir.json"], built.Value.Files.Select(p => p.Text));
    }

    /// <summary>
    /// The errors compiling <paramref name="statements"/> gives, in an assembly named as this one is, so the command's internal types
    /// are visible to it as to these tests and only what the types themselves allow compiles.
    /// </summary>
    private static List<string> Errors(string statements)
    {
        var code = $$"""
            using Haruspex.Cli;

            internal static class Snippet
            {
                internal static void Run()
                {
                    {{statements}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            typeof(FilesListTypeTests).Assembly.GetName().Name,
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return [.. compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString())];
    }
}
