using Haruspex.Ir;
using Haruspex.Schemas;

namespace Haruspex.Tests.Schemas;

/// <summary>
/// The schemas the writers check their files against (<see cref="HaruspexSchema"/>): each is the committed file itself, the IR's is the
/// one the model generates, a document that breaks one is refused with where and which rule, and a check that can't finish is a
/// refusal too, never a pass (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md).
/// </summary>
public class HaruspexSchemaTests
{
    /// <summary>A fixture's IR, which conforms.</summary>
    private static string FixtureIr() =>
        File.ReadAllText(Path.Combine(RepositoryPaths.Fixtures, "kennel", "expected", "kennel.rollup_and_having.ir.verified.json"));

    public static TheoryData<string> Schemas() => ["ir", "config", "report", "files"];

    private static HaruspexSchema Named(string name) => name switch
    {
        "ir" => HaruspexSchema.Ir,
        "config" => HaruspexSchema.Config,
        "report" => HaruspexSchema.Report,
        "files" => HaruspexSchema.FileList,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(Schemas))]
    public void Each_schema_checked_is_the_committed_file(string name)
    {
        var schema = Named(name);

        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryPaths.Root, schema.Path)).ReplaceLineEndings("\n"), schema.Text);
    }

    [Fact]
    public void The_ir_schema_checked_is_the_one_the_model_generates_at_the_version_it_writes()
    {
        // When the IR's version moves, the project file's HaruspexIrVersions names the new one (src/Haruspex.Schemas).
        Assert.Equal(IrJsonSchema.PublishedPath, HaruspexSchema.Ir.Path);
        Assert.Equal(IrJsonSchema.Write(), HaruspexSchema.Ir.Text);
    }

    [Fact]
    public void An_ir_schema_is_held_for_each_version_the_reader_reads_each_the_committed_file()
    {
        // A document is checked against its own label's schema, so each label the reader reads has its schema held, and no other.
        Assert.Equal(IrDocument.ReadableVersions.Order(StringComparer.Ordinal), HaruspexSchema.IrByVersion.Keys.Order(StringComparer.Ordinal));
        Assert.All(HaruspexSchema.IrByVersion, v =>
        {
            Assert.Equal($"schemas/ir/{v.Key}.schema.json", v.Value.Path);
            Assert.Equal(File.ReadAllText(Path.Combine(RepositoryPaths.Root, v.Value.Path)).ReplaceLineEndings("\n"), v.Value.Text);
        });
    }

    [Fact]
    public void A_document_that_conforms_passes() => Assert.IsType<Conformant>(HaruspexSchema.Ir.Check(FixtureIr()));

    [Fact]
    public void A_key_the_schema_does_not_allow_is_refused_where_it_is()
    {
        var planted = FixtureIr().Replace("\"source\": {", "\"planted\": 1,\n  \"source\": {", StringComparison.Ordinal);

        var broken = Assert.IsType<RuleBroken>(HaruspexSchema.Ir.Check(planted));

        Assert.Equal(("/planted", "/additionalProperties"), (broken.At, broken.Rule));
    }

    [Fact]
    public void A_value_of_the_wrong_type_is_refused_by_the_rule_it_breaks_not_the_property_that_holds_it()
    {
        var planted = FixtureIr().Replace("\"dialect\": \"tsql\"", "\"dialect\": 7", StringComparison.Ordinal);

        var broken = Assert.IsType<RuleBroken>(HaruspexSchema.Ir.Check(planted));

        Assert.Equal(("/source/dialect", "/properties/source/properties/dialect/type"), (broken.At, broken.Rule));
        Assert.Contains("string", broken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_that_is_not_json_is_refused_as_unfinished()
    {
        var unfinished = Assert.IsType<CheckUnfinished>(HaruspexSchema.FileList.Check("{\"about\": \"x\", \"files\": [}"));

        Assert.StartsWith("JsonReaderException", unfinished.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pattern_that_runs_out_of_time_is_refused_as_unfinished_never_passed()
    {
        // A backreference after a nested quantifier: the engine backtracks through every split of the a's before it fails.
        const string Schema = """{"$schema": "https://json-schema.org/draft/2020-12/schema", "$id": "https://example.invalid/slow.json", "type": "string", "pattern": "^(a+)+(?=b)\\1$"}""";

        var unfinished = Assert.IsType<CheckUnfinished>(HaruspexSchema.Check(Schema, "\"" + new string('a', 40) + "!\"", TimeSpan.FromMilliseconds(1)));

        Assert.StartsWith("RegexMatchTimeoutException", unfinished.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_time_limit_of_zero_is_refused_as_unfinished_never_passed()
    {
        var unfinished = Assert.IsType<CheckUnfinished>(HaruspexSchema.Check(HaruspexSchema.FileList.Text, """{"about": "x", "files": []}""", TimeSpan.Zero));

        Assert.StartsWith("ArgumentOutOfRangeException", unfinished.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_that_refers_outside_itself_is_refused_as_unfinished_and_nothing_is_fetched()
    {
        const string Schema = """{"$id": "https://example.invalid/refers.json", "$ref": "https://example.invalid/elsewhere.json"}""";

        var unfinished = Assert.IsType<CheckUnfinished>(HaruspexSchema.Check(Schema, "1", HaruspexSchema.PatternTimeout));

        Assert.StartsWith("JsonSchemaCompilationException", unfinished.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_schemas_with_one_id_compiled_at_the_same_moment_each_check_by_their_own_rules()
    {
        // The validator keeps the schemas it compiles by their $id, for the whole process, and a compile that meets another of the
        // same $id can be given the other's schema. The tests that plant a broken copy of a committed schema compile such pairs.
        // One round meets it only sometimes, so there are many: without the lock, every run of this test failed.
        const int AtOnce = 8;
        const int Rounds = 50;
        const string Real = """{"$schema": "https://json-schema.org/draft/2020-12/schema", "$id": "https://example.invalid/shared.json", "type": "string"}""";
        var planted = Real.Replace("\"string\"", "\"integer\"", StringComparison.Ordinal);
        var wrong = 0;
        using var together = new Barrier(AtOnce);
        var threads = Enumerable.Range(0, AtOnce).Select(i => new Thread(() =>
        {
            for (var round = 0; round < Rounds; round++)
            {
                var real = i % 2 == 0;
                var schema = HaruspexSchema.FromText("shared", real ? Real : planted);
                together.SignalAndWait();
                if (real != (schema.Check("\"text\"") is Conformant))
                    Interlocked.Increment(ref wrong);
            }
        })).ToList();

        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Equal(0, wrong);
    }

    [Fact]
    public void The_config_file_may_hold_comments_and_trailing_commas_and_the_other_files_may_not()
    {
        const string Commented = "// A comment.\n{\n  \"source\": \"database\", // and another\n  \"out\": \"generated\",\n}\n";

        Assert.IsType<Conformant>(HaruspexSchema.Config.Check(Commented));
        Assert.IsType<CheckUnfinished>(HaruspexSchema.FileList.Check("// A comment.\n{\"about\": \"x\", \"files\": []}"));
    }
}
