using System.Text.Json;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The IR file kept from each version of the format (<c>tests/ir-versions</c>): each version the reader reads is read and round
/// trips, and every older one is refused with a message that names its version, the version read and where in the file.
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
    /// Each version the reader reads: the current one, a document that holds a binary value; and 0.26, 0.25, 0.24 and 0.23, each
    /// the label of a document that says less, written alike by 0.27 (decision 0072's labelling by content).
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
    public void The_reader_reads_the_current_version_and_those_a_document_saying_less_is_written_in() =>
        Assert.Equal([IrDocument.CurrentVersion, IrDocument.UnnamedVersion, IrDocument.NullArgumentsVersion, IrDocument.ServicesVersion, IrDocument.FilterVersion, IrDocument.FunctionsVersion, IrDocument.ComputedAgainVersion, IrDocument.SessionStateVersion, IrDocument.ParametersVersion, IrDocument.EndpointsVersion, IrDocument.SchemaFactsVersion, IrDocument.XmlVersion, IrDocument.DescribedVersion, IrDocument.FoldersVersion, IrDocument.BuildsVersion, IrDocument.StampedVersion, IrDocument.ExplainedVersion, IrDocument.DeclaredVersion, IrDocument.BytesVersion, IrDocument.TableTypesVersion, IrDocument.SourcesVersion, IrDocument.CombinedVersion, IrDocument.OneDatabaseVersion], IrDocument.ReadableVersions);

    [Fact]
    public void A_document_is_labelled_0_39_exactly_when_it_holds_a_value_the_server_may_compute_again()
    {
        var again = File.ReadAllText(FileOf("0.39"));
        var session = File.ReadAllText(FileOf("0.38"));

        Assert.Equal("0.39", IrJsonReader.Read(again).Version);
        Assert.Equal("0.38", IrJsonReader.Read(session).Version);

        var early = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(again.Replace("\"irVersion\": \"0.39\"", "\"irVersion\": \"0.38\"", StringComparison.Ordinal)));
        Assert.EndsWith(".rule", early.Path, StringComparison.Ordinal);
        Assert.Contains("the rule \"computed-again\") is IR 0.39", early.Problem, StringComparison.Ordinal);

        var late = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(session.Replace("\"irVersion\": \"0.38\"", "\"irVersion\": \"0.39\"", StringComparison.Ordinal)));
        Assert.Equal("$.irVersion", late.Path);
        Assert.Contains("holds a value the server may compute again, and this one holds none", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_labelled_0_40_exactly_when_it_declares_a_clr_functions_json()
    {
        var declared = File.ReadAllText(FileOf("0.40"));
        var again = File.ReadAllText(FileOf("0.39"));

        Assert.Equal("0.40", IrJsonReader.Read(declared).Version);

        var early = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(declared.Replace("\"irVersion\": \"0.40\"", "\"irVersion\": \"0.39\"", StringComparison.Ordinal)));
        Assert.Equal("$.functions", early.Path);
        Assert.Contains("is IR 0.40", early.Problem, StringComparison.Ordinal);

        var late = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(again.Replace("\"irVersion\": \"0.39\"", "\"irVersion\": \"0.40\"", StringComparison.Ordinal)));
        Assert.Equal("$.irVersion", late.Path);
        Assert.Contains("declares the JSON a CLR function returns, and this one declares none", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_labelled_0_43_exactly_when_it_says_what_a_null_argument_does_to_a_parameter()
    {
        var refusing = File.ReadAllText(FileOf("0.43"));
        var documented = File.ReadAllText(FileOf("0.42"));

        Assert.Equal("0.43", IrJsonReader.Read(refusing).Version);

        var early = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(refusing.Replace("\"irVersion\": \"0.43\"", "\"irVersion\": \"0.42\"", StringComparison.Ordinal)));
        Assert.Equal("$.objects[0].parameters[0].nullable", early.Path);
        Assert.Contains("what a NULL argument does to a parameter is IR 0.43", early.Problem, StringComparison.Ordinal);

        var late = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(documented.Replace("\"irVersion\": \"0.42\"", "\"irVersion\": \"0.43\"", StringComparison.Ordinal)));
        Assert.Equal("$.irVersion", late.Path);
        Assert.Contains("says what a NULL argument does to a parameter, and this one says it of none", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_labelled_0_42_exactly_when_it_records_an_operation_of_a_service_s_document()
    {
        var documented = File.ReadAllText(FileOf("0.42"));
        var filtered = File.ReadAllText(FileOf("0.41"));

        Assert.Equal("0.42", IrJsonReader.Read(documented).Version);

        var early = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(documented.Replace("\"irVersion\": \"0.42\"", "\"irVersion\": \"0.41\"", StringComparison.Ordinal)));
        Assert.EndsWith(".document", early.Path, StringComparison.Ordinal);
        Assert.Contains("an operation of a service's OpenAPI document is IR 0.42", early.Problem, StringComparison.Ordinal);

        var late = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(filtered.Replace("\"irVersion\": \"0.41\"", "\"irVersion\": \"0.42\"", StringComparison.Ordinal)));
        Assert.Equal("$.irVersion", late.Path);
        Assert.Contains("records an operation of a service's OpenAPI document, and this one records none", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_labelled_0_41_exactly_when_it_holds_a_fact_a_filter_proves()
    {
        var filtered = File.ReadAllText(FileOf("0.41"));
        var declared = File.ReadAllText(FileOf("0.40"));

        Assert.Equal("0.41", IrJsonReader.Read(filtered).Version);

        var early = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(filtered.Replace("\"irVersion\": \"0.41\"", "\"irVersion\": \"0.40\"", StringComparison.Ordinal)));
        Assert.EndsWith(".facets.values", early.Path, StringComparison.Ordinal);
        Assert.Contains("a fact a filter proves (from \"filter\") is IR 0.41", early.Problem, StringComparison.Ordinal);

        var late = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(declared.Replace("\"irVersion\": \"0.40\"", "\"irVersion\": \"0.41\"", StringComparison.Ordinal)));
        Assert.Equal("$.irVersion", late.Path);
        Assert.Contains("holds a fact a filter proves, and this one holds none", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_labelled_0_27_exactly_when_it_holds_a_binary_value_however_deep()
    {
        var photo = IrSamples.Bytes("varbinary(10)", 10, isFixed: false);
        var nested = IrSamples.Everything with
        {
            Types = IrSamples.Everything.Types.ToDictionary(t => t.Key, t => t.Key != "OrderRow" ? t.Value : t.Value with
            {
                Fields = [.. t.Value.Fields, new IrField("photo", new IrJsonText(new IrArray(new IrUnion([photo, new IrScalar(IrScalarKind.String, null, null)]))), IrPresence.Always, [])],
            }),
        };

        Assert.Equal("0.28", IrSamples.Declared.Version);
        Assert.Equal("0.27", IrSamples.Binary.Version);
        Assert.Equal("0.27", nested.Version);
        Assert.Equal("0.26", IrSamples.Whole.Version);
        Assert.Equal("0.25", IrSamples.Derived.Version);
    }

    [Theory]
    [MemberData(nameof(Older))]
    public void An_older_version_s_file_is_refused_naming_both_versions(string version)
    {
        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(File.ReadAllText(FileOf(version))));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            $"$.irVersion is \"{version}\", and this reader reads IR 0.45, 0.44, 0.43, 0.42, 0.41, 0.40, 0.39, 0.38, 0.37, 0.36, 0.35, 0.34, 0.33, 0.32, 0.31, 0.30, 0.29, 0.28, 0.27, 0.26, 0.25, 0.24 and 0.23 only. Run haruspex generate again to write the file in this version.",
            e.Message);
    }

    private static string FileOf(string version) => Path.Combine(Folder, version + ".ir.json");

    private static IEnumerable<string> Versions() =>
        Directory.EnumerateFiles(Folder, "*.ir.json").Select(f => Path.GetFileName(f)[..^".ir.json".Length]).Order(StringComparer.Ordinal);
}
