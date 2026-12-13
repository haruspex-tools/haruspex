using System.Text.Json;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// The IR package's types (<c>packaging/npm/ir/types.d.mts</c>) say what documents say: <c>tsc</c> accepts every document in the
/// repository, read by the package's own reader and written as a literal, where a property the types lack is an error. That the
/// committed types are the ones the schema gives is held by <c>packaging/npm/test/ir-types.test.mjs</c>.
/// </summary>
public class IrPackageTypesTests
{
    private static readonly string[] Literals = ["*.mts"];

    [Fact]
    public void The_types_accept_every_document()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the IR package's types were not checked");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        using var folder = new TempDirectory();
        var names = IrPackage.WriteTo(folder, IrPackage.Documents());
        IrPackage.Run("literals.mjs", folder);
        var declarations = Path.Combine(RepositoryPaths.Root, "packaging", "npm", "ir", "api.d.mts").Replace('\\', '/');
        var config = folder.File("tsconfig.json", JsonSerializer.Serialize(new
        {
            extends = Path.Combine(RepositoryPaths.EmitCheck, "tsconfig.ir.json").Replace('\\', '/'),
            compilerOptions = new { module = "preserve", moduleResolution = "bundler", paths = new Dictionary<string, string[]> { ["haruspex-ir"] = [declarations] } },
            include = Literals,
        }));

        Compiles(config);
        Assert.Equal(names.Count, Directory.GetFiles(folder.Path, "*.mts").Length);
    }

    /// <summary>The package's modules are what its declarations say, and the declarations refuse what they should (<c>src/ir/declared.mts</c>).</summary>
    [Fact]
    public void The_modules_are_what_the_declarations_say()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the IR package's declarations were not checked");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Compiles("tsconfig.ir.json");
    }

    private static void Compiles(string config) =>
        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("node_modules", "typescript", "bin", "tsc"), "-p", config], RepositoryPaths.EmitCheck, out var output, out var why),
            $"tsc -p {config} failed ({why}):\n{output[..Math.Min(output.Length, 8000)]}");
}
