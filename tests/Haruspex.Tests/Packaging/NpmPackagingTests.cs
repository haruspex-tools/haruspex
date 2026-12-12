using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Haruspex.Cli;

namespace Haruspex.Tests.Packaging;

/// <summary>
/// The npm packages in <c>packaging/npm</c>: the launcher that runs a platform's binary and the script that packs the
/// tarballs. Their tests are JavaScript, run by Node's own test runner, so a change to either is tested wherever the rest
/// are, on every platform CI builds on.
/// </summary>
public class NpmPackagingTests
{
    [Fact]
    public void The_launcher_and_the_pack_script_pass_their_node_tests()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.Root, "the npm packages' tests were not run");

        // A glob, which Node expands itself (Node 21 and later), so the same argument works on every platform.
        Assert.True(
            EmitCheckPackage.TryRun("node", ["--test", "packaging/npm/test/*.test.mjs"], RepositoryPaths.Root, out var output, out var why),
            $"node --test failed ({why}):\n{output}");
    }

    /// <summary>
    /// The config schema in the npm package has as its <c>$id</c> the address the same version's <c>init</c> names
    /// (<see cref="SchemaAddress"/>): the script is JavaScript and the command C#, so only a package made here holds the two together.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_package_s_config_schema_names_the_address_the_command_of_its_version_names(bool release)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.Root, "no npm package was made");
        const string Commit = "0123abcd00000000000000000000000000000000";
        var version = release ? "1.2.3" : "0.0.0-preview-0123abcd";
        var terminal = new Terminal { Version = $"{version}+{Commit}", IsRelease = release };
        using var folder = new TempDirectory();
        StandInArtifact(folder, terminal.Version);

        string[] args = [Path.Combine(RepositoryPaths.Root, "packaging", "npm", "pack.mjs"), "--binaries", "binaries", "--out", "out", "--commit", Commit, "--only", "win32-x64", .. release ? ["--release", version] : Array.Empty<string>()];
        Assert.True(EmitCheckPackage.TryRun("node", args, folder.Path, out var output, out var why), $"pack.mjs failed ({why}):\n{output}");

        using var schema = JsonDocument.Parse(Packed(Path.Combine(folder.Path, "out", $"haruspex-{version}.tgz"), "package/haruspex.schema.json"));
        Assert.Equal(SchemaAddress.Of(SchemaAddress.ConfigFile, terminal), schema.RootElement.GetProperty("$id").GetString());
    }

    /// <summary>A stand-in for the Windows binary's artifact, which the script packs on any platform: a file that says <paramref name="version"/>, and the licences.</summary>
    private static void StandInArtifact(TempDirectory folder, string version)
    {
        const string Artifact = "binaries/haruspex-win-x64";
        folder.File($"{Artifact}/haruspex.exe", $"stand-in\0{version}\0");
        folder.File($"{Artifact}/LICENSE", "stand-in");
        folder.File($"{Artifact}/licenses/Microsoft.NETCore.App.Runtime.NativeAOT.win-x64.10.0.0/LICENSE.TXT", "stand-in");
        folder.File($"{Artifact}/licenses/Microsoft.NETCore.App.Runtime.NativeAOT.win-x64.10.0.0/THIRD-PARTY-NOTICES.TXT", "stand-in");
        folder.File($"{Artifact}/licenses/runtime.win-x64.Microsoft.DotNet.ILCompiler.10.0.0/THIRD-PARTY-NOTICES.TXT", "stand-in");
        var committed = Path.Combine(RepositoryPaths.Root, "packaging", "licenses");
        foreach (var file in Directory.GetDirectories(committed).SelectMany(Directory.GetFiles))
        {
            var copy = Path.Combine(folder.Path, Artifact, "licenses", Path.GetRelativePath(committed, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private static string Packed(string tarball, string name)
    {
        using var file = File.OpenRead(tarball);
        using var unzipped = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(unzipped);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.Name != name)
                continue;
            using var reader = new StreamReader(entry.DataStream!);
            return reader.ReadToEnd();
        }

        throw new InvalidOperationException($"{tarball} holds no {name}.");
    }
}
