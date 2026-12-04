using System.Text;
using Haruspex.Diagnostics;

namespace Haruspex.Tests.Surface;

/// <summary>
/// A config file that writes a key or a value under a name the table of deprecations replaces is read as if it wrote the new name,
/// with a warning (HAR3026) at the place it wrote the old one; every problem in what it holds names the old name, as written; and
/// both names in one object are an error. Proved on <see cref="InventedDeprecations"/>.
/// </summary>
public class ConfigDeprecationTests
{
    private static Outcome<HaruspexConfig> Read(string text, Deprecations? table = null) =>
        ConfigReader.Read(Encoding.UTF8.GetBytes(text), "haruspex.json", Path.Combine(Path.GetTempPath(), "project"), null, table ?? InventedDeprecations.Table);

    private static List<string> Lines(Outcome<HaruspexConfig> read) => [.. read.Diagnostics.Select(d => d.ToString())];

    [Fact]
    public void A_key_under_its_old_name_is_read_as_the_new_one_and_warns_where_it_is_written()
    {
        var old = Read("{\n  \"outFolder\": \"generated\"\n}");
        var current = Read("{\n  \"out\": \"generated\"\n}");

        Assert.Equal(current.Expected().Out, old.Expected().Out);
        Assert.Empty(current.Diagnostics);
        Assert.Equal(["haruspex.json:2:3: warning HAR3026: outFolder: \"outFolder\" is deprecated: write \"out\" instead. haruspex 0.2.0 removes it."], Lines(old));
    }

    [Fact]
    public void A_key_under_both_its_names_in_one_object_is_an_error_not_a_choice()
    {
        var read = Read("""{ "outFolder": "a", "out": "b" }""");

        Assert.IsType<Failed<HaruspexConfig>>(read);
        var problem = Assert.Single(read.Diagnostics);
        Assert.Equal("HAR3003", problem.Code.ToString());
        Assert.Contains("\"outFolder\" and \"out\" are one setting", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_problem_in_what_a_key_under_its_old_name_holds_names_the_old_name_at_its_line()
    {
        var top = Read("{\n  \"outFolder\": 3\n}");
        var nested = Read("{\n  \"procedures\": {\n    \"sales.get_order\": { \"typeName\": \"\" }\n  }\n}");

        Assert.Contains("haruspex.json:2:16: error HAR3005: outFolder: must be a string.", Lines(top));
        Assert.Contains(Lines(nested), l => l.StartsWith("haruspex.json:3:38: error HAR", StringComparison.Ordinal) && l.Contains("procedures[\"sales.get_order\"].typeName: ", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines(nested), l => l.Contains(".name", StringComparison.Ordinal));
    }

    [Fact]
    public void A_key_is_renamed_only_in_the_object_the_table_names()
    {
        var nested = Read("""{ "procedures": { "sales.get_order": { "typeName": "Order" } } }""");
        var elsewhere = Read("""{ "typeName": "Order" }""");

        Assert.Equal("Order", Assert.Single(nested.Expected().Procedures).Name);
        Assert.Contains(Lines(nested), l => l.Contains("warning HAR3026: procedures[\"sales.get_order\"].typeName: \"typeName\" is deprecated: write \"name\" instead.", StringComparison.Ordinal));
        Assert.Equal("HAR3004", Assert.Single(elsewhere.Diagnostics).Code.ToString());
    }

    [Fact]
    public void A_value_under_its_old_word_is_read_as_the_new_one_and_warns_where_it_is_written()
    {
        var objects = Read("""{ "objects": "loose" }""");
        var emit = Read("""{ "emit": ["zod", "jsonschema"] }""");

        Assert.Equal(ObjectsPolicy.Strip, objects.Expected().Objects);
        Assert.Equal(Read("""{ "emit": ["zod", "json-schema"] }""").Expected().Emitters, emit.Expected().Emitters);
        Assert.Equal(["haruspex.json:1:14: warning HAR3026: objects: \"loose\" is deprecated: write \"strip\" instead. haruspex 0.2.0 removes it."], Lines(objects));
        Assert.Equal(["haruspex.json:1:19: warning HAR3026: emit[1]: \"jsonschema\" is deprecated: write \"json-schema\" instead. haruspex 0.2.0 removes it."], Lines(emit));
    }

    [Fact]
    public void A_word_is_renamed_only_as_the_value_of_the_setting_the_table_names()
    {
        var read = Read("""{ "comments": "loose" }""");

        Assert.Equal("HAR3005", Assert.Single(read.Diagnostics).Code.ToString());
    }

    [Fact]
    public void The_shipped_table_reads_no_invented_name()
    {
        var read = Read("""{ "outFolder": "generated" }""", Deprecations.Shipped);

        Assert.Equal("HAR3004", Assert.Single(read.Diagnostics).Code.ToString());
    }
}
