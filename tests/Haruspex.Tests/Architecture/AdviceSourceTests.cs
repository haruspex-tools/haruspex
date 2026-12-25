using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Haruspex.Tests.Architecture;

/// <summary>
/// What can be done about an unknown or a null is written in one place, <c>IrWaysOut</c>, which knows where the config file takes an
/// entry. A text written elsewhere can ask for one the next run refuses, so a string that names such an entry outside it, and outside
/// the config layer, which says what is wrong with an entry already written, fails here.
/// Why: docs/decisions/0250-advice-is-given-for-the-place-as-well-as-the-reason.md.
/// </summary>
public class AdviceSourceTests
{
    /// <summary>What a string that asks for an entry holds.</summary>
    private static readonly string[] Entries = ["\"results\"", "\"paths\"", "\"nullable\": false", "procedures[\""];

    /// <summary>
    /// The files that may name one: the ways out themselves, and what a baseline needs beside them, whose texts
    /// <c>GenerateBaselineTests</c> follows (docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md).
    /// </summary>
    private static readonly string[] Allowed = ["src/Haruspex.Ir/IrWaysOut.cs", "src/Haruspex.Cli/Check.cs", "src/Haruspex.Cli/CombinedTypes.cs"];

    [Fact]
    public void No_text_outside_the_ways_out_asks_for_an_entry_of_the_config_file()
    {
        var found = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Select(f => (Path: Path.GetRelativePath(RepositoryPaths.Root, f).Replace('\\', '/'), Text: f))
            .Where(f => !f.Path.StartsWith("src/Haruspex.Config/", StringComparison.Ordinal) && !Allowed.Contains(f.Path))
            .SelectMany(f => Asking(f.Path, File.ReadAllText(f.Text)))
            .Order(StringComparer.Ordinal);

        Assert.Empty(found);
    }

    [Fact]
    public void The_check_finds_an_entry_in_a_string_whole_or_interpolated_and_not_in_a_comment()
    {
        const string Planted = """
            class C
            {
                // Declare it under "results".
                string A = "declare them in \"results\"";
                string B(string id) => $"declare procedures[\"{id}\"].results";
                string D = "its results are unknown";
            }
            """;

        Assert.Equal(["planted.cs:4", "planted.cs:5"], Asking("planted.cs", Planted));
    }

    /// <summary>The place of each string in a file that names an entry.</summary>
    private static IEnumerable<string> Asking(string file, string text) =>
        CSharpSyntaxTree.ParseText(text).GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .Select(n => n switch
            {
                LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => (Node: n, Text: literal.Token.ValueText),
                InterpolatedStringTextSyntax part => (Node: n, Text: part.TextToken.ValueText),
                _ => (Node: n, Text: ""),
            })
            .Where(s => Entries.Any(e => s.Text.Contains(e, StringComparison.Ordinal)))
            .Select(s => $"{file}:{s.Node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
}
