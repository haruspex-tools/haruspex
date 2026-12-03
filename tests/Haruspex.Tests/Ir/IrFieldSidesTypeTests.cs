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
    public void A_side_may_say_optional_as_a_database_s_own_field_may()
    {
        // Since 0.28 a database's own field is optional for a key its declared JSON schema doesn't require, and since 0.47 a side,
        // that database's field, may say so (docs/decisions/0166-a-side-may-say-optional.md).
        var optional = new IrField("code", new IrScalar(IrScalarKind.String, null, "char(3)"), IrPresence.Optional, []);
        Assert.Equal(IrPresence.Optional, IrFieldSide.Of(optional).Presence);
        Assert.Equal(IrPresence.Optional, new IrFieldSide(IrPresence.Optional, [], "int").Presence);
        Assert.Equal(IrPresence.Optional, (Side with { Presence = IrPresence.Optional }).Presence);
    }

    [Theory]
    [InlineData("always, always", "always")]
    [InlineData("always null, always", "always")]
    [InlineData("omitted-when-null, always", "omitted-when-null")]
    [InlineData("omitted-when-null, omitted-when-null null", "omitted-when-null")]
    [InlineData("omitted-when-null, always null", "optional")]
    [InlineData("omitted-when-null null, always null", "optional")]
    [InlineData("optional, always", "optional")]
    [InlineData("optional, omitted-when-null", "optional")]
    [InlineData("optional null, always null", "optional")]
    public void A_side_that_stands_for_several_fields_of_one_database_says_what_each_does(string fields, string joined)
    {
        // Each field as "presence" or "presence null" (a nullable column). Never null and always sent is also never left out when
        // null, so it joins omitted-when-null as that; one sent as null beside one left out when null, or one that may be left out
        // whatever its value, is only optional (0.47).
        var each = fields.Split(", ").Select((f, i) =>
        {
            var words = f.Split(' ');
            IrNullReason[] because = words.Length > 1 ? [new IrNullReason(IrNullRule.NullableColumn, $"shop.orders.c{i}")] : [];
            return new IrField("note", new IrScalar(IrScalarKind.String, null, "nvarchar(20)"), IrWireNames.TryParse(words[0], out IrPresence p) ? p : throw new ArgumentException(f), [.. because]);
        }).ToList();

        var side = IrFieldSide.Joined(each);

        Assert.Equal(joined, IrWireNames.Of(side.Presence));
        Assert.Equal(each.Sum(f => f.NullableBecause.Count), side.NullableBecause.Count);
        Assert.Equal("nvarchar(20)", side.Sql);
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
