using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Haruspex.Tests.Sources;

/// <summary>
/// No committed DACPAC says whose machine built it. DacFx records each referenced package, and an extracted one's assembly, by an
/// absolute path on the build machine, so a package built in a person's folders would publish their name and the folders'. A rooted path
/// may only be one that <c>build.sh</c> makes in a container: in a new temporary folder, or in root's NuGet packages. That is a list
/// of what is allowed, so a folder nobody thought of fails too.
/// </summary>
public partial class DacpacBuildPathTests
{
    private static string Packages => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs");

    [Fact]
    public void No_committed_package_records_a_folder_of_the_machine_that_built_it()
    {
        var packages = Directory.EnumerateFiles(Packages, "*.dacpac", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(packages);
        Assert.Empty(packages.SelectMany(p => Unexpected(File.ReadAllBytes(p)).Select(found =>
            $"{Path.GetRelativePath(Packages, p)}: {found}: build it in a container, as tests/dacpacs/README.md says")));
    }

    [Theory]
    [InlineData("/Users/ada/Source/orchard/press.dacpac")]
    [InlineData("/home/ada/orchard/press.dacpac")]
    [InlineData("""C:\Users\ada\orchard\press.dacpac""")]
    [InlineData("C:/Users/ada/orchard/press.dacpac")]
    [InlineData("""\\server\ada\press.dacpac""")]
    [InlineData("file:///srv/ada/press.dacpac")]
    [InlineData("/private/tmp/orchard/press.dacpac")]
    [InlineData("/tmp/session-1/press.dacpac")]
    [InlineData("/var/folders/ab/T/press.dacpac")]
    [InlineData("/mnt/c/Users/ada/press.dacpac")]
    [InlineData("/root/orchard/press.dacpac")]
    [InlineData("/unlisted-folder/orchard/press.dacpac")]
    public void A_path_from_a_build_machine_is_found_in_a_package_s_model(string path) =>
        Assert.Single(Unexpected(Package("model.xml", Encoding.UTF8.GetBytes($"""<Metadata Name="FileName" Value="{path}" />"""))));

    [Theory]
    [InlineData("/tmp/tmp.Ab12Cd34Ef/projects/press/bin/Debug/press.dacpac")]
    [InlineData("/root/.nuget/packages/microsoft.sqlserver.dacpacs.master/170.0.0/tools/master.dacpac")]
    [InlineData("press.dacpac")]
    [InlineData("https://schemas.example.com/home/ada")]
    public void A_path_a_container_gives_is_allowed(string path) =>
        Assert.Empty(Unexpected(Package("model.xml", Encoding.UTF8.GetBytes($"""<Metadata Name="FileName" Value="{path}" />"""))));

    [Fact]
    public void A_path_is_found_in_every_part_of_a_package()
    {
        const string Path = "/home/ada/orchard/press.dacpac";
        Assert.Single(Unexpected(Package("Origin.xml", Encoding.UTF8.GetBytes($"<Source>{Path}</Source>"))));
        Assert.Single(Unexpected(Package("predeploy.sql", Encoding.Unicode.GetBytes($"-- from {Path}\n"))));
        Assert.Single(Unexpected(Package("predeploy.sql", Encoding.BigEndianUnicode.GetBytes($"-- from {Path}\n"))));
        Assert.Single(Unexpected(Package(Path, [])));
        Assert.Single(Unexpected(Package(Path[1..], [])));
        Assert.Single(Unexpected(Package(Path[1..].Replace('/', '\\'), [])));
        Assert.Single(Unexpected(Package("model.xml", [], packageComment: $"built from {Path}")));
        Assert.Single(Unexpected(Package("model.xml", [], entryComment: $"built from {Path}")));
    }

    private static byte[] Package(string entry, byte[] content, string packageComment = "", string entryComment = "")
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.Comment = packageComment;
            var made = zip.CreateEntry(entry);
            made.Comment = entryComment;
            using var stream = made.Open();
            stream.Write(content);
        }

        return bytes.ToArray();
    }

    /// <summary>The rooted paths that aren't allowed, each after the part of the package that holds it.</summary>
    private static IEnumerable<string> Unexpected(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        var parts = new List<(string Where, string Text)> { ("the package's comment", zip.Comment) };
        foreach (var entry in zip.Entries)
        {
            using var content = new MemoryStream();
            using (var stream = entry.Open())
                stream.CopyTo(content);
            // Without its zero bytes, UTF-16 text of either order reads as the ASCII a path is written in.
            parts.Add((entry.FullName, Encoding.Latin1.GetString([.. content.ToArray().Where(b => b != 0)])));
            parts.Add(("an entry's name", entry.FullName));
            // A zip's entries are named from its root without the first slash, and some tools write Windows's separator.
            parts.Add(("an entry's name", "/" + entry.FullName.Replace('\\', '/').TrimStart('/')));
            parts.Add(($"the comment of {entry.FullName}", entry.Comment));
        }

        return parts.SelectMany(p => Rooted().Matches(p.Text).Where(m => !Allowed().IsMatch(m.Value)).Select(m => $"{p.Where} holds {m.Value}")).Distinct();
    }

    /// <summary>
    /// A path from a drive, a share or a <c>file:</c> address; from a folder at a Unix root that holds people's files, wherever it is
    /// written; and from any folder at the root where it is the whole of an XML attribute, since SQL holds XPaths of that shape.
    /// </summary>
    [GeneratedRegex("""(?<![A-Za-z0-9])[A-Za-z]:[\\/][^"'<>|\s]+|(?<!\\)\\\\[A-Za-z0-9][\w.$-]*\\[^"'<>|\s]+|file:/[^"'<>|\s]+|(?<![\w./-])/(?:Users|home|root|private|tmp|var|mnt|media|opt|usr|srv|etc|Volumes|workspace|github|builds?|src|app|repo|w)/[^"'<>|\s]+|(?<==")/[^/"<>\s]+/[^"<>]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Rooted();

    [GeneratedRegex(@"^/(?:tmp/tmp\.[A-Za-z0-9]+/|root/\.nuget/packages/)(?!.*/\.\./)", RegexOptions.CultureInvariant)]
    private static partial Regex Allowed();
}
