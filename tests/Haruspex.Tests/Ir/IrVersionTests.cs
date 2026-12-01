using System.Text.Json;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The IR file kept from each version of the format (<c>tests/ir-versions</c>): the current version's is read and round trips, and
/// every older one is refused with a message that names its version, the version read, where in the file, and what to run.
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

    /// <summary>The one version the reader reads, the current one (decision 0162).</summary>
    public static TheoryData<string> Readable { get; } = [.. IrDocument.ReadableVersions];

    [Theory]
    [MemberData(nameof(Readable))]
    public void A_readable_version_s_file_is_read_and_writes_back_byte_for_byte(string version)
    {
        var text = File.ReadAllText(FileOf(version));

        Assert.Equal(text, IrJsonWriter.Write(IrJsonReader.Read(text)));
    }

    [Fact]
    public void The_reader_reads_the_current_version_alone_a_label_never_used_before_the_reset()
    {
        Assert.Equal([IrDocument.CurrentVersion], IrDocument.ReadableVersions);

        // 0.1 was a label of 9 Nov 2026, with other claims: the reset takes one no file of an earlier format holds.
        Assert.Equal("0.46", IrDocument.CurrentVersion);
    }

    [Fact]
    public void Every_document_is_written_in_the_current_version_whatever_it_holds() =>
        Assert.All(
            [IrSamples.Everything, IrSamples.Combined, IrSamples.Derived, IrSamples.Whole, IrSamples.Binary, IrSamples.Declared, IrSamples.Stamped, IrSamples.NullDefault],
            document => Assert.StartsWith($"{{\n  \"irVersion\": \"{IrDocument.CurrentVersion}\",\n", IrJsonWriter.Write(document), StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Older))]
    public void An_older_version_s_file_is_refused_with_a_message_to_write_it_again(string version)
    {
        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(File.ReadAllText(FileOf(version))));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            $"$.irVersion is \"{version}\", and this reader reads IR 0.46 only. Write the file again from its source with haruspex generate, which writes IR 0.46.",
            e.Message);
    }

    private static string FileOf(string version) => Path.Combine(Folder, version + ".ir.json");

    private static IEnumerable<string> Versions() =>
        Directory.EnumerateFiles(Folder, "*.ir.json").Select(f => Path.GetFileName(f)[..^".ir.json".Length]).Order(StringComparer.Ordinal);
}
