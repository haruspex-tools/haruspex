using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The IR file kept from each version of the format (<c>tests/ir-versions</c>): each version the reader reads is read and round
/// trips, and every older one is refused with a message that names its version, the versions read, where in the file, and what to run.
/// </summary>
public class IrVersionTests
{
    private static string Folder => Path.Combine(RepositoryPaths.Root, "tests", "ir-versions");

    public static TheoryData<string> Older { get; } =
        [.. Versions().Where(v => !IrDocument.ReadableVersions.Contains(v))];

    [Fact]
    public void There_is_a_file_for_every_version_up_to_the_current_one()
    {
        var current = Version.Parse(IrDocument.CurrentVersion);

        Assert.Equal(
            Enumerable.Range(1, current.Minor).Select(minor => $"0.{minor}"),
            Versions().OrderBy(Version.Parse));
    }

    [Fact]
    public void Each_file_is_named_for_the_version_it_holds() =>
        Assert.All(Versions(), version =>
        {
            using var json = JsonDocument.Parse(File.ReadAllText(FileOf(version)));
            Assert.Equal(version, json.RootElement.GetProperty("irVersion").GetString());
        });

    /// <summary>
    /// The versions the reader reads: 0.46, the reset (decision 0162), 0.47, a side that says optional (decision 0166), and 0.48, the
    /// definitions of xml schema collections, CLR types and assemblies (decision 0170).
    /// </summary>
    public static TheoryData<string> Readable { get; } = [.. IrDocument.ReadableVersions];

    [Theory]
    [MemberData(nameof(Readable))]
    public void A_readable_version_s_file_is_read_and_writes_back_byte_for_byte(string version)
    {
        var text = File.ReadAllText(FileOf(version));

        Assert.Equal(text, IrJsonWriter.Write(IrJsonReader.Read(text)));
    }

    [Fact]
    public void The_reader_reads_the_reset_and_the_labels_after_it()
    {
        Assert.Equal(["0.46", "0.47", "0.48", "0.49"], IrDocument.ReadableVersions);

        // 0.1 was a label of 9 Nov 2026, with other claims: the reset took one no file of an earlier format holds.
        Assert.Equal("0.46", IrDocument.ResetVersion);
        Assert.Equal("0.47", IrDocument.OptionalSideVersion);
        Assert.Equal("0.48", IrDocument.UserTypesVersion);
        Assert.Equal("0.49", IrDocument.CurrentVersion);
    }

    [Fact]
    public void A_document_is_labelled_by_what_it_holds_0_47_with_a_side_that_says_optional_0_48_with_a_definition_and_0_49_with_inferred_content() =>
        Assert.All(
            [IrSamples.Everything, IrSamples.Combined, IrSamples.Derived, IrSamples.Whole, IrSamples.Binary, IrSamples.Declared, IrSamples.Stamped, IrSamples.NullDefault, IrSamples.OptionalSide, IrSamples.UserTypes, IrSamples.Inferred],
            document => Assert.StartsWith(
                $"{{\n  \"irVersion\": \"{(document == IrSamples.Inferred ? "0.49" : document == IrSamples.UserTypes ? "0.48" : document == IrSamples.OptionalSide ? "0.47" : "0.46")}\",\n",
                IrJsonWriter.Write(document),
                StringComparison.Ordinal));

    /// <summary>The files of the versions the reader reads that are older than the current one: 0.46, the reset, and 0.47.</summary>
    public static TheoryData<string> OlderReadable { get; } =
        [.. IrDocument.ReadableVersions.Where(v => v != IrDocument.CurrentVersion)];

    /// <summary>
    /// Labelled by content (decision 0168): a version only adds, so a document of an older label the reader reads is a document of
    /// the current one, and the current label's schema passes it. Every fixture's committed IR, each labelled 0.46, is held to the
    /// same schema by <c>IrJsonSchemaTests</c> and read back byte for byte by <c>IrRoundTripTests</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(OlderReadable))]
    public void An_older_readable_version_s_file_passes_the_current_version_s_schema(string version) =>
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, File.ReadAllText(FileOf(version))));

    /// <summary>
    /// A label newer than the reader's is refused by its path before anything else in the document is read (decision 0168), wherever
    /// in the file it is: a newer version may add a case that weakens a claim, so a reader that read past what it doesn't know would
    /// claim more than the document does. The document here is the sample with every node, its label put last and a property no
    /// version has put before it, so a reader that skipped what it doesn't know would read it, and one that read in order would stop
    /// at the property. The current version's schema refuses the label too, at the label, in the same document without that
    /// property (which the schema would refuse whatever the label).
    /// </summary>
    [Theory]
    [InlineData("0.50")]
    [InlineData("1.0")]
    [InlineData("2.0")]
    public void A_newer_label_is_refused_by_its_path_before_anything_else_is_read(string version)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Everything))!.AsObject();
        json.Remove("irVersion");
        json["addedByANewerVersion"] = true;
        json["irVersion"] = version;
        var text = json.ToJsonString();

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(text));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            $"$.irVersion is \"{version}\", and this reader reads IR 0.46, 0.47, 0.48 and 0.49 only. Write the file again from its source with haruspex generate, which writes one of them.",
            e.Message);
        json.Remove("addedByANewerVersion");
        Assert.StartsWith("/irVersion: ", Assert.Single(SchemaErrors.Of(HaruspexSchema.Ir, json.ToJsonString())), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Older))]
    public void An_older_version_s_file_is_refused_with_a_message_to_write_it_again(string version)
    {
        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(File.ReadAllText(FileOf(version))));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            $"$.irVersion is \"{version}\", and this reader reads IR 0.46, 0.47, 0.48 and 0.49 only. Write the file again from its source with haruspex generate, which writes one of them.",
            e.Message);
    }

    private static string FileOf(string version) => Path.Combine(Folder, version + ".ir.json");

    private static IEnumerable<string> Versions() =>
        Directory.EnumerateFiles(Folder, "*.ir.json").Select(f => Path.GetFileName(f)[..^".ir.json".Length]).Order(StringComparer.Ordinal);
}
