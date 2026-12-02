using Haruspex.Ir;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What <see cref="IrFieldSides"/> lets be built (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md):
/// a combined field's sides are the baseline's alone, the candidate's alone or both, so sides with neither, which the IR's schema
/// refuses and which the record of two nullable sides could hold until the file was written, don't compile, and a null forced
/// past the compiler is refused as the case is built. The reader's refusal of a file with neither side is
/// <c>IrFieldSourceTests</c>'s.
/// </summary>
public class IrFieldSidesTypeTests
{
    /// <summary>The assemblies the test runs with, so a snippet sees the IR's types as this test does.</summary>
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(IrFieldSides).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Haruspex.Collections.EquatableArray<>).Assembly.Location),
    ];

    private static readonly IrFieldSide Side = new(IrPresence.Always, [], "int");

    /// <summary>
    /// The snippets are compiled, not run: each is a use the types are meant to make impossible, and a test can only show that by
    /// asking the compiler, since code that doesn't compile can't be in a test. Warnings are errors, as in every project here, so a
    /// null where a side goes is refused. Each row expects its own error code, so a snippet that fails for another reason (a typo)
    /// fails the test instead of passing it.
    /// </summary>
    public static TheoryData<string, string, string> RefusedByTheCompiler() => new()
    {
        { "neither side, as the record of two nullable sides held it", "new IrFieldSides(null, null);", "CS0144" },
        { "the baseline's alone, with no side", "new IrBaselineOnly(null);", "CS8625" },
        { "the candidate's alone, with no side", "new IrCandidateOnly(null);", "CS8625" },
        { "both, with neither", "new IrBothSides(null, null);", "CS8625" },
        { "a side taken away after it is built", "_ = new IrBaselineOnly(Side()) with { Baseline = null };", "CS8625" },
    };

    [Fact]
    public void Sides_built_from_their_parts_compile() =>
        Assert.Empty(Errors("IrFieldSides[] sides = [new IrBaselineOnly(Side()), new IrCandidateOnly(Side()), new IrBothSides(Side(), Side())];"));

    [Theory]
    [MemberData(nameof(RefusedByTheCompiler))]
    public void Sides_with_neither_database_s_field_fail_to_compile(string what, string code, string error)
    {
        var errors = Errors(code);
        Assert.True(errors.Any(e => e.Contains(error, StringComparison.Ordinal)), $"{what}: expected {error}, got\n{string.Join("\n", errors)}");
    }

    [Fact]
    public void A_null_side_forced_past_the_compiler_is_refused_as_the_case_is_built()
    {
        Assert.Throws<ArgumentNullException>(() => new IrBaselineOnly(null!));
        Assert.Throws<ArgumentNullException>(() => new IrCandidateOnly(null!));
        Assert.Throws<ArgumentNullException>(() => new IrBothSides(Side, null!));
        Assert.Throws<ArgumentNullException>(() => new IrBothSides(null!, Side));
        Assert.Throws<ArgumentNullException>(() => new IrBothSides(Side, Side) with { Baseline = null! });
        Assert.Throws<ArgumentNullException>(() => new IrBothSides(Side, Side) with { Candidate = null! });
    }

    [Fact]
    public void A_side_that_says_optional_is_refused_as_it_is_built()
    {
        // A side is one database's own field; only a combined field may be left out whatever its value, so a side taken from
        // one, as combining two databases once did with a type that met two of the baseline's, is refused where it is made.
        var combined = new IrField("code", new IrScalar(IrScalarKind.String, null, "char(3)"), IrPresence.Optional, []);
        Assert.Throws<ArgumentException>(() => IrFieldSide.Of(combined));
        Assert.Throws<ArgumentException>(() => new IrFieldSide(IrPresence.Optional, [], "int"));
        Assert.Throws<ArgumentException>(() => Side with { Presence = IrPresence.Optional });
        Assert.Equal(IrPresence.OmittedWhenNull, (Side with { Presence = IrPresence.OmittedWhenNull }).Presence);
    }

    /// <summary>The errors compiling <paramref name="statements"/> gives, warnings included as errors, beside a method that makes a side.</summary>
    private static List<string> Errors(string statements)
    {
        var code = $$"""
            using Haruspex.Ir;

            internal static class Snippet
            {
                internal static void Run()
                {
                    {{statements}}
                }

                private static IrFieldSide Side() => new(IrPresence.Always, [], "int");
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
