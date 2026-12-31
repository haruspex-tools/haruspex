using Haruspex.Cli;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Architecture;

/// <summary>
/// No file of SQL is read but by <see cref="SourceText"/> (docs/decisions/0244-a-file-of-sql-is-decoded-strictly.md), held by the
/// compiled code: every method of a shipped assembly that uses a member that reads a file is <see cref="SourceText"/>'s or is
/// listed here with why what it reads is no file of SQL, or is read strictly another way. The framework's readers put another
/// character where a byte can't be decoded, so a new one fails here until it says which it is.
/// </summary>
public class SourceReadsTests
{
    /// <summary>The framework's members that read a file, or decode a stream as text or XML.</summary>
    private static readonly string[] Reads =
    [
        "System.IO.File.ReadAllText", "System.IO.File.ReadAllTextAsync", "System.IO.File.ReadAllLines", "System.IO.File.ReadAllLinesAsync",
        "System.IO.File.ReadLines", "System.IO.File.ReadLinesAsync", "System.IO.File.ReadAllBytes", "System.IO.File.ReadAllBytesAsync",
        "System.IO.File.Open", "System.IO.File.OpenRead", "System.IO.File.OpenText", "System.IO.File.OpenHandle",
        "System.IO.FileInfo.Open", "System.IO.FileInfo.OpenRead", "System.IO.FileInfo.OpenText",
        "System.IO.FileStream..ctor", "System.IO.StreamReader..ctor",
        "System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile", "System.IO.Compression.ZipFile.Open", "System.IO.Compression.ZipFile.OpenRead",
        "System.IO.Compression.ZipArchiveEntry.Open", "System.IO.Compression.ZipArchiveEntry.OpenAsync",
        "System.Xml.XmlReader.Create", "System.Xml.Linq.XDocument.Load", "System.Xml.Linq.XElement.Load", "System.Xml.XmlDocument.Load",
    ];

    private const string Xml = "XML, which its reader decodes strictly, by its own declaration.";

    private const string Json = "JSON, read as bytes, which its parser refuses when they aren't UTF-8.";

    private const string Own = "A file haruspex wrote, or the last run's output: no source.";

    private const string Embedded = "A resource of the assembly, not a file.";

    private static readonly Dictionary<string, string> Others = new(StringComparer.Ordinal)
    {
        ["ProjectFile.Load"] = Xml,
        ["PackageLines.Line"] = Xml,
        ["DacPackage.Part"] = Xml,
        ["XmlSchemaReader.Read"] = "XML already in a string, from a script or a package read before.",
        ["XmlSchemaCanonicalForm.Digests"] = "XML already in a string, from a script or a package read before.",
        ["DacPackage.Open"] = "A package's bytes, a zip archive, whose deployment scripts SourceText decodes.",
        ["DacPackage.DeploymentScripts"] = "The bytes of a package's part, which SourceText decodes.",
        ["ConfigReader.ReadFile"] = Json,
        ["SchemaFiles.Load"] = Json,
        ["SchemaFiles.Peek"] = Json,
        ["OpenApiDocuments.ReadFile"] = Json,
        ["EarlierOutput.Read"] = Own,
        ["EarlierOutput.ReadIr"] = Own,
        ["OutputList.Read"] = Own,
        ["Init.Run"] = "Creates the config file, and reads nothing.",
        ["HaruspexSchema.Resource"] = Embedded,
        ["CollationFold.Read"] = Embedded,
        ["ServerNames.Read"] = Embedded,
    };

    private static IEnumerable<string> Shipped() =>
        Directory.GetFiles(AppContext.BaseDirectory, "Haruspex.*.dll")
            .Where(f => Path.GetFileNameWithoutExtension(f) is not ("Haruspex.Tests" or "Haruspex.Analysers"))
            .Append(typeof(HaruspexCli).Assembly.Location)
            .Distinct(StringComparer.Ordinal);

    [Fact]
    public void Every_method_that_reads_a_file_is_the_one_reader_or_says_why_it_need_not_be()
    {
        var found = Shipped().SelectMany(a => Readers(a, _ => true)).Where(m => m != $"{nameof(SourceText)}.{nameof(SourceText.TryRead)}").ToList();
        var unlisted = found.Where(m => !Others.ContainsKey(m)).ToList();
        var stale = Others.Keys.Where(m => !found.Contains(m)).ToList();

        Assert.True(unlisted.Count == 0, $"These methods read a file. One of SQL is read with {nameof(SourceText)}; any other is listed here with why:\n{string.Join("\n", unlisted)}");
        Assert.True(stale.Count == 0, $"Listed as reading a file, but no longer do:\n{string.Join("\n", stale)}");
    }

    [Fact]
    public void The_check_finds_a_read_wherever_a_compiler_puts_it()
    {
        // So that the check can't pass by seeing nothing.
        var found = Readers(typeof(SourceReadsTests).Assembly.Location, t => t == nameof(PlantedReads));

        Assert.Equal(["PlantedReads.InALambda", "PlantedReads.InALocalFunction", "PlantedReads.InAnIterator", "PlantedReads.Later", "PlantedReads.Opened", "PlantedReads.Whole"], found);
    }

    private static IEnumerable<string> Readers(string assembly, Func<string, bool> types) =>
        MemberReads.Of(assembly, types)
            .Where(c => Reads.Any(r => c.EndsWith(": " + r, StringComparison.Ordinal)))
            .Select(c => c[..c.IndexOf(':', StringComparison.Ordinal)])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
}
