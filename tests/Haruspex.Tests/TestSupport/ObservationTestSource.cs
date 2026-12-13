using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Haruspex.Tests.TestSupport;

/// <summary>
/// A test method of the differential tests as its source writes it, so that a table's citation of it can be checked. This project
/// doesn't reference the differential tests, so they are parsed with the C# compiler: a test's extent is then the method's own,
/// whether its body is a block or an expression, and whatever lies between its attributes.
/// </summary>
/// <param name="Name">The method's name.</param>
/// <param name="Code">Its attributes, signature and body, without the comments: a comment that names a function doesn't call it.</param>
/// <param name="Strings">
/// The text of every string in <paramref name="Code"/> as the source writes it, one to a line, an interpolated one whole with its
/// holes, and then of each string constant of its class, in the same file, that <paramref name="Code"/> names. A test's SQL is
/// here, where <paramref name="Code"/> also has C# names that may be a SQL function's. SQL that another method or a script writes
/// isn't, so a test cited for it says it itself.
/// </param>
internal sealed record ObservationTestSource(string Name, string Code, string Strings)
{
    /// <summary>
    /// Every test method of the differential tests' observation and grid classes, in any of their parts
    /// (<c>FunctionObservationTests.Strings.cs</c>), by name.
    /// </summary>
    public static IReadOnlyDictionary<string, ObservationTestSource> All => Read.Value;

    private static readonly Lazy<Dictionary<string, ObservationTestSource>> Read = new(() => Directory
        .EnumerateFiles(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests"), "*.cs")
        .Where(f => Path.GetFileName(f).Split('.')[0] is var type && (type.EndsWith("ObservationTests", StringComparison.Ordinal) || type.EndsWith("GridTests", StringComparison.Ordinal)))
        .SelectMany(f => In(File.ReadAllText(f)))
        .ToDictionary(t => t.Name, StringComparer.Ordinal));

    /// <summary>Each test method, one with <c>[Fact]</c> or <c>[Theory]</c>, of a source file.</summary>
    public static IEnumerable<ObservationTestSource> In(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => m.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is "Fact" or "Theory"))
            .Select(m => new ObservationTestSource(
                m.Identifier.ValueText,
                string.Concat(m.DescendantTokens().Select(t => string.Concat(t.LeadingTrivia.Where(IsSpace)) + t + string.Concat(t.TrailingTrivia.Where(IsSpace)))),
                string.Join("\n", StringsIn(m).Concat(ConstantsNamedIn(m).SelectMany(StringsIn)))));

    private static IEnumerable<SyntaxNode> StringsIn(SyntaxNode node) => node.DescendantNodes(n => !IsString(n)).Where(IsString);

    /// <summary>The constants of a method's class, in the part of it the method is in, that the method names.</summary>
    private static IEnumerable<VariableDeclaratorSyntax> ConstantsNamedIn(MethodDeclarationSyntax method)
    {
        var names = method.DescendantNodes().OfType<IdentifierNameSyntax>().Select(n => n.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        return method.Parent!.ChildNodes().OfType<FieldDeclarationSyntax>() // Never null: a method of a parsed file is in a type or the file.
            .Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword))
            .SelectMany(f => f.Declaration.Variables)
            .Where(v => names.Contains(v.Identifier.ValueText));
    }

    private static bool IsString(SyntaxNode node) =>
        node.IsKind(SyntaxKind.StringLiteralExpression) || node.IsKind(SyntaxKind.Utf8StringLiteralExpression) || node.IsKind(SyntaxKind.InterpolatedStringExpression);

    private static bool IsSpace(SyntaxTrivia trivia) => trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
}
