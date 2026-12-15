using Haruspex.Collections;
using Haruspex.Ir;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What <see cref="IrValueMatch"/> lets be built (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md):
/// only a canonical match holds a fold, and it holds the fold itself, so a fold beside another match, a canonical match without
/// one and a set naming a fold the document lacks don't compile, and a null forced past the compiler is refused as the case is
/// built. The reader's refusals of each in a file are <c>IrJsonReaderTests</c>'.
/// </summary>
public class IrValueMatchTypeTests
{
    /// <summary>The assemblies the test runs with, so a snippet sees the IR's types as this test does.</summary>
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(IrValueMatch).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(EquatableArray<>).Assembly.Location),
    ];

    private static readonly IrFold Fold = new("", [new("A", "Aa")]);

    /// <summary>
    /// The snippets are compiled, not run: each is a use the types are meant to make impossible. Warnings are errors, as in every
    /// project here, so a null where a fold goes is refused. Each row expects its own error code, so a snippet that fails for
    /// another reason fails the test instead of passing it.
    /// </summary>
    public static TheoryData<string, string, string> RefusedByTheCompiler() => new()
    {
        { "a fold's name beside a match, as the set held it", "_ = new IrValueSet([], IrValueMatch.Exact, [], \"Latin1_General_100_CI_AS.codepage\");", "CS1729" },
        { "the set's own fold, which it no longer has", "_ = new IrValueSet([], IrValueMatch.Exact, []).Fold;", "CS1061" },
        { "a canonical match with no fold", "_ = new IrCanonicalMatch(\"Latin1_General_100_CI_AS.codepage\");", "CS7036" },
        { "a canonical match with a null fold", "_ = new IrCanonicalMatch(\"Latin1_General_100_CI_AS.codepage\", null);", "CS8625" },
        { "a canonical match with a null name", "_ = new IrCanonicalMatch(null, Fold());", "CS8625" },
        { "a fold taken away after it is built", "_ = new IrCanonicalMatch(\"n\", Fold()) with { Fold = null };", "CS8625" },
        { "a match built from the root", "_ = new IrValueMatch();", "CS0144" },
    };

    [Fact]
    public void Each_match_built_from_its_parts_compiles() =>
        Assert.Empty(Errors("IrValueMatch[] matches = [IrValueMatch.Exact, IrValueMatch.Collation, IrValueMatch.Padded, new IrCanonicalMatch(\"n\", Fold())];"));

    [Theory]
    [MemberData(nameof(RefusedByTheCompiler))]
    public void A_fold_apart_from_a_canonical_match_fails_to_compile(string what, string code, string error)
    {
        var errors = Errors(code);
        Assert.True(errors.Any(e => e.Contains(error, StringComparison.Ordinal)), $"{what}: expected {error}, got\n{string.Join("\n", errors)}");
    }

    [Fact]
    public void A_null_forced_past_the_compiler_is_refused_as_the_case_is_built()
    {
        Assert.Throws<ArgumentNullException>(() => new IrCanonicalMatch("n", null!));
        Assert.Throws<ArgumentNullException>(() => new IrCanonicalMatch(null!, Fold));
        Assert.Throws<ArgumentNullException>(() => new IrCanonicalMatch("n", Fold) with { Fold = null! });
        Assert.Throws<ArgumentNullException>(() => new IrCanonicalMatch("n", Fold) with { FoldName = null! });
    }

    [Fact]
    public void Two_canonical_matches_are_equal_only_when_their_names_and_folds_both_are()
    {
        var other = Fold with { Ignored = "-" };

        Assert.Equal(new IrCanonicalMatch("n", Fold), new IrCanonicalMatch("n", Fold));
        Assert.NotEqual(new IrCanonicalMatch("n", Fold), new IrCanonicalMatch("n", other));
        Assert.NotEqual(new IrCanonicalMatch("n", Fold), new IrCanonicalMatch("m", Fold));
        Assert.Equal(IrValueMatch.Exact, new IrExactMatch());
        Assert.NotEqual<IrValueMatch>(IrValueMatch.Exact, IrValueMatch.Padded);
    }

    /// <summary>The errors compiling <paramref name="statements"/> gives, warnings included as errors, beside a method that makes a fold.</summary>
    private static List<string> Errors(string statements)
    {
        var code = $$"""
            using Haruspex.Collections;
            using Haruspex.Ir;

            internal static class Snippet
            {
                internal static void Run()
                {
                    {{statements}}
                }

                private static IrFold Fold() => new("", [new("A", "Aa")]);
            }
            """;
        var compilation = CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));
        return [.. compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString())];
    }
}
