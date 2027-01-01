using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Haruspex.Tests.Architecture;

/// <summary>
/// Names from SQL are compared in one place, <c>NameComparison</c>, by the collation the server compares them with
/// (docs/decisions/0220-names-are-compared-as-the-collation-compares-them.md). A comparison that ignores case by itself is a second rule beside it,
/// and each one found so far gave a wrong claim under some collation (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md).
/// So every place in <c>src/</c> that ignores case is counted, by file, with what it compares. One against a literal or a constant is a keyword or a
/// system name, and isn't counted. A new one fails here: compare a name with <c>NameComparison</c>, or add to the table what else it compares.
/// </summary>
public class NameComparisonTests
{
    private const string Command = "a word where the command should be, to suggest the command that was meant";
    private const string Asked = "a name the config file or the command line gives, looked up in the project: where it finds nothing that is reported";
    private const string BesideMay = "a name as written, asked beside NameComparison, so that a statement never counts for less";
    private const string Collation = "a collation's name";
    private const string Documents = "a name in two documents, or in one, already settled by the run that wrote it";
    private const string Elsewhere = "a name of another database or the system's, whose spellings are gathered into one node of the graph: none is of an object that is defined";
    private const string Encoding = "an encoding's name, in an XML declaration";
    private const string Escape = "the two digits of an escape in a URL, written one way";
    private const string Files = "a path, a package's or a file's name, or a name of MSBuild's";
    private const string Guarded = "a name in a namespace HAR1022 keeps free of pairs that differ only in case, or a list that is unknown or refused where two do";
    private const string Http = "a URL's scheme or host, a method or a media type";
    private const string Itself = "the comparison itself";
    private const string Library = "an assembly's or a database's name, which a reference gives";
    private const string Sqlcmd = "a sqlcmd variable's name";
    private const string System = "a keyword, or a name of SQL Server's own, which it finds ignoring case under every collation";
    private const string TypeScript = "a name for TypeScript, made from one";

    /// <summary>How many places in each file of <c>src/</c> ignore case, and what they compare. The file says more where that isn't plain.</summary>
    private static readonly Dictionary<string, (int Count, string What)> Allowed = new(StringComparer.Ordinal)
    {
        ["Haruspex.Cli/Acknowledgements.cs"] = (1, Asked),
        ["Haruspex.Cli/Check.cs"] = (2, Asked),
        ["Haruspex.Cli/CombinedTypes.cs"] = (2, Asked),
        ["Haruspex.Cli/Explain.cs"] = (6, Asked),
        ["Haruspex.Cli/ExplainSources.cs"] = (4, Files),
        ["Haruspex.Cli/MistypedCommand.cs"] = (1, Command),
        ["Haruspex.Cli/ModuleRun.cs"] = (1, Collation),
        ["Haruspex.Cli/ModuleSet.cs"] = (1, Files),
        ["Haruspex.Cli/Output/JsonReport.cs"] = (1, System),
        ["Haruspex.Cli/SqlProject.cs"] = (2, Asked),
        ["Haruspex.Cli/StaleFiles.cs"] = (2, Files),
        ["Haruspex.Cli/StarterSchemas.cs"] = (2, Asked),
        ["Haruspex.Config/BaselineDeclarations.cs"] = (2, Asked),
        ["Haruspex.Config/ColumnDeclarationCheck.cs"] = (3, Asked),
        ["Haruspex.Config/ConfigApplying.cs"] = (2, Asked),
        ["Haruspex.Config/ConfigReader.cs"] = (8, Asked),
        ["Haruspex.Config/HaruspexConfig.cs"] = (1, Asked),
        ["Haruspex.Config/JsonSchemaAnnotations.cs"] = (5, Asked),
        ["Haruspex.Config/ModuleAssignment.cs"] = (2, Asked),
        ["Haruspex.Config/ModuleNames.cs"] = (1, Asked),
        ["Haruspex.Config/NamePattern.cs"] = (1, Asked),
        ["Haruspex.Config/NameSettler.cs"] = (2, Asked),
        ["Haruspex.Config/NamingRules.cs"] = (3, TypeScript),
        ["Haruspex.Config/ObjectPattern.cs"] = (1, Asked),
        ["Haruspex.Config/OpenApiDocuments.cs"] = (1, Http),
        ["Haruspex.Config/OpenApiService.cs"] = (2, Http),
        ["Haruspex.Config/ParameterDeclarationCheck.cs"] = (1, Asked),
        ["Haruspex.Config/ProcedureSelection.cs"] = (1, Asked),
        ["Haruspex.Config/ResultsAnnotations.cs"] = (2, Asked),
        ["Haruspex.Config/SchemaAddresses.cs"] = (1, Escape),
        ["Haruspex.Emit.Mssql/Planning/FunctionPlanner.cs"] = (2, System),
        ["Haruspex.Ir/IrClaimText.cs"] = (1, Documents),
        ["Haruspex.Ir/IrClrTypes.cs"] = (3, Documents),
        ["Haruspex.Ir/IrCombination.TableTypes.cs"] = (3, Documents),
        ["Haruspex.Ir/IrCombination.UserTypes.cs"] = (2, Documents),
        ["Haruspex.Ir/IrCodePages.cs"] = (1, Collation),
        ["Haruspex.Ir/IrComparison.cs"] = (1, Collation),
        ["Haruspex.Ir/IrFit.TableTypes.cs"] = (2, Documents),
        ["Haruspex.Ir/IrFit.UserTypes.cs"] = (2, Documents),
        ["Haruspex.Ir/IrFit.cs"] = (3, Documents),
        ["Haruspex.Ir/IrJsonReader.cs"] = (3, Documents),
        ["Haruspex.Ir/IrSqlTypes.Reads.cs"] = (1, System),
        ["Haruspex.Ir/IrSqlTypes.cs"] = (2, System),
        ["Haruspex.Ir/IrTableType.cs"] = (1, Documents),
        ["Haruspex.SqlServer.Graph/NodeList.cs"] = (1, Elsewhere),
        ["Haruspex.SqlServer.Inference/AcceptedDefinitions.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/AcceptedExpressions.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/AcceptedQueries.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/ArgumentRefusals.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Cardinality.FoundRows.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Cardinality.KeysOut.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Cardinality.OutsideLookups.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Inference/Cardinality.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/CollationRefusals.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/ColumnSlot.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Inference/DeclaredFunctions.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/DeclaredParameters.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/DocumentRefusals.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/FiredTriggers.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/FlowState.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/GroupedExpressions.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/IrInference.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Inference/KnownTable.cs"] = (4, Guarded),
        ["Haruspex.SqlServer.Inference/NotFoundColumns.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Inference/OperandTypes.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/ParameterReads.cs"] = (2, Collation),
        ["Haruspex.SqlServer.Inference/QueryLevels.cs"] = (1, BesideMay),
        ["Haruspex.SqlServer.Inference/ReceivingVariable.cs"] = (1, Collation),
        ["Haruspex.SqlServer.Inference/RestCalls.cs"] = (1, Http),
        ["Haruspex.SqlServer.Inference/SetOperationRefusals.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/SeveralObjects.cs"] = (3, Guarded),
        ["Haruspex.SqlServer.Inference/StringCollation.cs"] = (2, Collation),
        ["Haruspex.SqlServer.Inference/TempColumn.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Typer.Binary.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.FunctionTable.cs"] = (3, System),
        ["Haruspex.SqlServer.Inference/Typer.LevelRefusals.cs"] = (2, System),
        ["Haruspex.SqlServer.Inference/Typer.Masking.cs"] = (3, System),
        ["Haruspex.SqlServer.Inference/Typer.Pivot.cs"] = (1, Collation),
        ["Haruspex.SqlServer.Inference/Typer.Refinement.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.RegularExpressions.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.Relations.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Typer.ShortestPath.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.Vectors.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.Views.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Typer.Windows.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Typer.Xml.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/UrlTemplate.cs"] = (3, Http),
        ["Haruspex.SqlServer.Inference/UserTypeDefinitions.cs"] = (1, Library),
        ["Haruspex.SqlServer.Inference/Walker.Json.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Inference/Walker.Receiving.cs"] = (3, Guarded),
        ["Haruspex.SqlServer.Inference/Walker.Refusals.cs"] = (1, System),
        ["Haruspex.SqlServer.Inference/Walker.Rest.cs"] = (1, Http),
        ["Haruspex.SqlServer.Inference/Walker.TableDefinitions.cs"] = (5, Guarded),
        ["Haruspex.SqlServer.Inference/Walker.cs"] = (1, System),
        ["Haruspex.SqlServer.Model/CollationCatalogue.cs"] = (4, Collation),
        ["Haruspex.SqlServer.Model/DatabaseModel.cs"] = (5, $"{Library}; and json and vector, keywords, against the project's own type of that name: a column may write it in either case, and its type is read without it"),
        ["Haruspex.SqlServer.Model/DeclaredTable.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Model/Descriptions.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Model/ITable.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Model/NameChange.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Model/NameComparison.Accents.g.cs"] = (1, Collation),
        ["Haruspex.SqlServer.Model/NameComparison.cs"] = (5, Itself),
        ["Haruspex.SqlServer.Model/NameMap.cs"] = (2, Itself),
        ["Haruspex.SqlServer.Model/ObjectName.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Model/ServerNames.cs"] = (1, Itself),
        ["Haruspex.SqlServer.Model/Table.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Model/TableType.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/Binder.Columns.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/Binder.Names.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/BuiltInFunctions.cs"] = (1, System),
        ["Haruspex.SqlServer.Semantics/BuiltInType.cs"] = (1, System),
        ["Haruspex.SqlServer.Semantics/CheckReader.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/Collations/CollationFold.cs"] = (2, Collation),
        ["Haruspex.SqlServer.Semantics/ForQueries.cs"] = (3, System),
        ["Haruspex.SqlServer.Semantics/ExplicitNames.cs"] = (2, System),
        ["Haruspex.SqlServer.Semantics/LocalName.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/NameEnvironment.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/ResolvedType.cs"] = (1, System),
        ["Haruspex.SqlServer.Semantics/ScanHint.cs"] = (1, System),
        ["Haruspex.SqlServer.Semantics/SchemaNames.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/ScopedFinder.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Semantics/StatementNames.cs"] = (4, Guarded),
        ["Haruspex.SqlServer.Semantics/TableFacts.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Semantics/SystemProcedure.cs"] = (1, System),
        ["Haruspex.SqlServer.Semantics/XmlSchemaText.cs"] = (1, Encoding),
        ["Haruspex.SqlServer.Semantics/WrittenNamesFinder.Strings.cs"] = (5, System),
        ["Haruspex.SqlServer.Syntax/SqlDepth.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/BatchSeparators.cs"] = (1, Sqlcmd),
        ["Haruspex.SqlServer.Sources/CaseVariants.cs"] = (2, Guarded),
        ["Haruspex.SqlServer.Sources/ClrAssemblyImage.cs"] = (2, Library),
        ["Haruspex.SqlServer.Sources/Dacpacs/DacpacReader.cs"] = (2, Files),
        ["Haruspex.SqlServer.Sources/Dacpacs/PackageSet.cs"] = (6, Files),
        ["Haruspex.SqlServer.Sources/Dacpacs/TableReader.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Sources/Dacpacs/TypeSpecifier.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/ColumnRename.cs"] = (1, BesideMay),
        ["Haruspex.SqlServer.Sources/DescriptionFinder.cs"] = (8, Guarded),
        ["Haruspex.SqlServer.Sources/ExtendedPropertyCalls.cs"] = (3, System),
        ["Haruspex.SqlServer.Sources/WrittenName.cs"] = (1, BesideMay),
        ["Haruspex.SqlServer.Syntax/LiteralDynamicSql.cs"] = (3, System),
        ["Haruspex.SqlServer.Sources/DeploymentScripts.cs"] = (1, Sqlcmd),
        ["Haruspex.SqlServer.Sources/ModuleTransactions.cs"] = (2, System),
        ["Haruspex.SqlServer.Sources/RemovedNames.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/MaskChange.cs"] = (2, BesideMay),
        ["Haruspex.SqlServer.Sources/NameChanges.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/ObjectsMeant.cs"] = (2, BesideMay),
        ["Haruspex.SqlServer.Sources/PackageLines.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/ConditionEvaluator.cs"] = (3, Files),
        ["Haruspex.SqlServer.Sources/Projects/DiskPath.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/EvaluatedProject.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/FolderListings.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/Glob.cs"] = (2, Files),
        ["Haruspex.SqlServer.Sources/Projects/ItemSpecs.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/PackageCache.cs"] = (2, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectEvaluator.cs"] = (13, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectFiles.cs"] = (12, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectItem.cs"] = (1, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectProperties.cs"] = (4, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectReading.cs"] = (11, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectReferences.cs"] = (2, Files),
        ["Haruspex.SqlServer.Sources/Projects/ProjectSettings.cs"] = (2, Files),
        ["Haruspex.SqlServer.Sources/QueryFileReader.cs"] = (3, Guarded),
        ["Haruspex.SqlServer.Syntax/Renaming.cs"] = (1, System),
        ["Haruspex.SqlServer.Syntax/SqlcmdVariableReference.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/Replacements.cs"] = (3, BesideMay),
        ["Haruspex.SqlServer.Sources/SchemaCreations.cs"] = (4, Guarded),
        ["Haruspex.SqlServer.Sources/SchemaDeclarations.cs"] = (6, Guarded),
        ["Haruspex.SqlServer.Sources/ScriptCreations.cs"] = (6, Guarded),
        ["Haruspex.SqlServer.Sources/ScriptParser.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/ScriptReader.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/Spellings.cs"] = (1, Guarded),
        ["Haruspex.SqlServer.Sources/SqlcmdVariables.cs"] = (2, Sqlcmd),
        ["Haruspex.SqlServer.Sources/TransactionGuards.cs"] = (1, System),
        ["Haruspex.SqlServer.Sources/UnreadDeployment.cs"] = (2, System),
        ["Haruspex.SqlServer.Sources/WeakeningStatements.cs"] = (1, BesideMay),
        ["Haruspex.SqlServer.Syntax/BatchVariables.cs"] = (3, Guarded),
        ["Haruspex.SqlServer.Syntax/SyntaxReader.cs"] = (3, Guarded),
    };

    [Fact]
    public void Every_comparison_in_src_that_ignores_case_is_counted_with_what_it_compares()
    {
        var src = Path.Combine(RepositoryPaths.Root, "src");
        var found = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(f => Uses(Path.GetRelativePath(src, f).Replace('\\', '/'), File.ReadAllText(f)))
            .ToLookup(u => u.File, u => $"  {u.File}:{u.Line}: {u.Text}");

        var wrong = Allowed.Keys.Union(found.Select(f => f.Key)).Order(StringComparer.Ordinal)
            .Where(f => found[f].Count() != Allowed.GetValueOrDefault(f).Count)
            .Select(f => $"{f} has {found[f].Count()}, where {Allowed.GetValueOrDefault(f).Count} are expected:\n{string.Join("\n", found[f])}");
        Assert.True(
            !wrong.Any(),
            "A name from SQL is compared with NameComparison, by its collation. Anything else that ignores case is counted here, with what it compares:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void The_check_finds_a_comparison_of_names_and_passes_one_with_a_constant()
    {
        const string Planted = """
            class C
            {
                private const string Hint = "MAXDOP";
                bool A(string x, string y) => x.Equals(y, StringComparison.OrdinalIgnoreCase);
                bool B(string x) => x.Equals("inserted", StringComparison.OrdinalIgnoreCase) || x.StartsWith(Hint, StringComparison.OrdinalIgnoreCase);
                HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
                HashSet<string> kinds = new(StringComparer.OrdinalIgnoreCase) { "VALUE", "ARRAY" };
                bool D(string x, string y) => x.ToUpperInvariant() == y.ToUpperInvariant();
                string E(string x) => $"SQL Server refuses {x.ToUpperInvariant()}.";
                bool F(string x, string y) => NameComparison.Folds(x, y);
                bool G(string x, string y) => names.Contains(x, NameComparison.Folded);
                bool H(NameComparison collation, string x, string y) => collation.May(x, y);
            }
            """;

        Assert.Equal([4, 6, 8, 8, 10, 11], Uses("planted.cs", Planted).Select(u => u.Line));
    }

    /// <summary>Each place in a file that ignores case, but one that compares with a literal or a constant.</summary>
    private static IEnumerable<(string File, int Line, string Text)> Uses(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        var constants = root.DescendantNodes().OfType<FieldDeclarationSyntax>().Where(f => f.Modifiers.Any(SyntaxKind.ConstKeyword))
            .SelectMany(f => f.Declaration.Variables).Select(v => v.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            // In an interpolated string it writes a message.
            if (!IgnoresCase(name) || name.FirstAncestorOrSelf<InterpolationSyntax>() is not null)
                continue;
            var use = name.Ancestors().FirstOrDefault(a => a is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax) ?? name;
            var line = name.GetLocation().GetLineSpan().StartLinePosition.Line;
            if (!IsWithAConstant(use, constants))
                yield return (file, line + 1, root.SyntaxTree.GetText().Lines[line].ToString().Trim());
        }
    }

    private static bool IgnoresCase(IdentifierNameSyntax name) => name.Identifier.ValueText switch
    {
        // The one comparison that ignores case for every collation, right only where HAR1022 keeps a namespace free of pairs.
        "Folds" or "Folded" => name.Parent is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "NameComparison" } },
        var other => other.EndsWith("IgnoreCase", StringComparison.Ordinal) || other.StartsWith("ToUpper", StringComparison.Ordinal) || other.StartsWith("ToLower", StringComparison.Ordinal),
    };

    /// <summary>Whether what a call compares, or what a set or dictionary holds as it is made, is written there.</summary>
    private static bool IsWithAConstant(SyntaxNode use, HashSet<string> constants)
    {
        bool Constant(ExpressionSyntax? e) => e is LiteralExpressionSyntax || (e is IdentifierNameSyntax { Identifier.ValueText: var name } && constants.Contains(name));
        return use switch
        {
            InvocationExpressionSyntax call => call.ArgumentList.Arguments.Any(a => Constant(a.Expression)) || (call.Expression is MemberAccessExpressionSyntax { Expression: var on } && Constant(on)),
            BaseObjectCreationExpressionSyntax { Initializer.Expressions: { Count: > 0 } held } => held.All(e => e switch
            {
                InitializerExpressionSyntax pair => Constant(pair.Expressions[0]),
                AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax { ArgumentList.Arguments: [var key] } } => Constant(key.Expression),
                _ => Constant(e),
            }),
            _ => false,
        };
    }
}
