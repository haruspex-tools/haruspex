using System.Text;
using System.Text.Json;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.TypeScript.Printing;

namespace Haruspex.Tests.Emit.TypeScript;

/// <summary>
/// Comments, keys and strings as every printer of TypeScript writes them, given the awkward text a bracketed identifier or an
/// extended property may hold. What is written is compiled with <c>tsc</c> and, where it has a value, loaded and read back.
/// </summary>
public class TypeScriptTextTests
{
    /// <summary>Strings a literal must escape, or must leave alone.</summary>
    private static readonly string[] Strings =
    [
        "", "plain", "it's", "\"quoted\"", "`tick` ${value}", "\\", "ends in \\", "\\'", "\\\"", "\\n is not a line break", "a\nb", "a\rb", "a\r\nb", "\t\b\f\v\0",
        "0\01", "\u001f\u007f\u0085", "\u2028", "\u2029", "a\u2028b\u2029c", "\u00a0\u00ad\u200b" + (char)0xfeff, "é 漢 😀", "</script>", "*/ // /*", "__proto__",
    ];

    /// <summary>Keys an object may have: reserved words, names a literal gives a meaning, numbers, and text that is no identifier.</summary>
    private static readonly string[] Keys =
    [
        "id", "$a_1", "_", "class", "default", "delete", "get", "set", "async", "static", "constructor", "toString", "null", "undefined", "NaN",
        "0", "1", "01", "-1", "1.5", "1e3", "10n", "1st", "", " ", "unit price", "a-b", "a.b", "[a]", "é", "漢", "😀",
        "it's", "\"q\"", "a\\", "a\nb", "a\rb", "a\u2028b", "a\u2029b", "*/", "@id", "#id", "...rest",
    ];

    /// <summary>Text that would end a comment early, each followed by what is no TypeScript, so that a comment that ends there doesn't compile.</summary>
    private static readonly string[] Comments =
        ["a */ ) b", "a **/ ) b", "*/", "a *", "/", "a \n ) b", "a \r ) b", "a \r\n ) b", "a \u2028 ) b", "a \u2029 ) b", "a \\*/ ) b", "a *\n/ ) b"];

    [Fact]
    public void What_is_written_compiles_and_reads_back_as_the_text_it_was_given()
    {
        var text = new StringBuilder();
        foreach (var comment in Comments)
            text.Append("// ").Append(TypeScriptText.Comment(comment)).Append('\n').Append(TypeScriptText.Documentation([comment], "")).Append(TypeScriptText.Documentation([comment, comment], ""));
        text.Append("export const double = [").AppendJoin(", ", Strings.Select(TypeScriptText.DoubleQuoted)).Append("]\n");
        text.Append("export const single = [").AppendJoin(", ", Strings.Select(TypeScriptText.SingleQuoted)).Append("]\n");
        text.Append("export interface Keys {\n").Append(string.Concat(Keys.Select((key, i) => $"  {TypeScriptText.Key(key)}: {i}\n"))).Append("}\n");
        text.Append("export const keys: Keys = {\n").Append(string.Concat(Keys.Select((key, i) => $"  {TypeScriptText.Key(key)}: {i},\n"))).Append("}\n");
        text.Append("export const getters = {\n").Append(string.Concat(Keys.Select((key, i) => $"  get {TypeScriptText.Key(key)}() {{ return {i} }},\n"))).Append("}\n");

        var read = CompiledAndLoaded(text.ToString());

        Assert.Equal(Strings, read.GetProperty("double").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(Strings, read.GetProperty("single").EnumerateArray().Select(s => s.GetString()));
        // In the keys' own order, since JavaScript puts a key that is an array index, such as 0, before the others.
        foreach (var written in new[] { "keys", "getters" })
            Assert.Equal(Keys, read.GetProperty(written).EnumerateObject().OrderBy(p => p.Value.GetInt32()).Select(p => p.Name));
    }

    /// <summary>
    /// <c>__proto__</c> is a key of a type as any other is, and in an object literal, quoted or not, it is none: it sets the object's
    /// prototype. No way of writing it here would do, so the planner refuses it (<see cref="TypeScriptNames.IsUnusableKey"/>).
    /// </summary>
    [Fact]
    public void Proto_is_a_key_of_a_type_and_not_of_an_object_literal_which_is_why_it_is_refused()
    {
        var key = TypeScriptText.Key("__proto__");

        var read = CompiledAndLoaded(
            $"interface T {{ {key}: 1 }}\nexport const typed: T[{TypeScriptText.SingleQuoted("__proto__")}] = 1\n" +
            $"export const bare = Object.keys({{ {key}: {{}} }})\nexport const quoted = Object.keys({{ {TypeScriptText.DoubleQuoted("__proto__")}: {{}} }})\n");

        Assert.Equal("""{"bare":[],"quoted":[],"typed":1}""", read.GetRawText());
        Assert.True(TypeScriptNames.IsUnusableKey("__proto__"));
    }

    [Theory]
    [InlineData("it's \"it\"", "\"it's \\\"it\\\"\"", "'it\\'s \\\"it\\\"'")]
    [InlineData("a\\b\nc", "\"a\\\\b\\nc\"", "'a\\\\b\\nc'")]
    [InlineData("\u2028\u2029", "\"\\u2028\\u2029\"", "'\\u2028\\u2029'")]
    [InlineData("é", "\"é\"", "'é'")]
    public void A_string_is_escaped_as_in_json_and_a_single_quote_only_between_single_quotes(string text, string inDoubleQuotes, string inSingleQuotes)
    {
        Assert.Equal(inDoubleQuotes, TypeScriptText.DoubleQuoted(text));
        Assert.Equal(inSingleQuotes, TypeScriptText.SingleQuoted(text));
    }

    /// <summary>
    /// Half of a surrogate pair alone is no text, and UTF-8, which the module is written in, can't hold it. The IR's reader refuses it
    /// and a description that holds it is passed over, so a literal of one fails here rather than be written as another string.
    /// </summary>
    [Theory]
    [InlineData(0xd83d)]
    [InlineData(0xde00)]
    public void A_literal_of_half_a_surrogate_pair_is_refused_rather_than_written_as_another_string(int half)
    {
        var text = "a" + (char)half;

        Assert.Throws<ArgumentException>(() => TypeScriptText.DoubleQuoted(text));
        Assert.Throws<ArgumentException>(() => TypeScriptText.SingleQuoted(text));
        Assert.Throws<ArgumentException>(() => TypeScriptText.Key(text));
    }

    [Theory]
    [InlineData("order_id", "order_id")]
    [InlineData("class", "class")]
    [InlineData("1st", "\"1st\"")]
    [InlineData("", "\"\"")]
    [InlineData("é", "\"é\"")]
    public void A_key_is_quoted_unless_it_is_an_identifier(string key, string written) => Assert.Equal(written, TypeScriptText.Key(key));

    [Theory]
    [InlineData("a */ b", "a *\\/ b")]
    [InlineData("a\r\nb", "a  b")]
    [InlineData("a\u2028b\u2029c", "a b c")]
    [InlineData("a @b", "a @b")]
    public void A_comment_s_text_keeps_all_but_what_would_end_it(string text, string written) => Assert.Equal(written, TypeScriptText.Comment(text));

    [Fact]
    public void A_documentation_comment_is_one_line_for_one_and_a_line_each_for_more()
    {
        Assert.Equal("", TypeScriptText.Documentation([], "  "));
        Assert.Equal("  /** One. */\n", TypeScriptText.Documentation(["One."], "  "));
        Assert.Equal("  /**\n   * One.\n   * Two *\\/.\n   */\n", TypeScriptText.Documentation(["One.", "Two */."], "  "));
        Assert.Equal("/**\n * \\@a b@c \\@d '@e' \\@f \u200b\\@g\n * @internal\n */\n", TypeScriptText.Documentation(["@a b@c @d '@e'\n@f \u200b@g"], "", TypeScriptText.InternalTag));
    }

    [Fact]
    public void A_description_is_a_line_for_each_of_its_own_without_blank_ones_and_with_no_tag()
    {
        Assert.Empty(TypeScriptText.DescriptionLines(null));
        Assert.Empty(TypeScriptText.DescriptionLines(" \r\n"));
        Assert.Equal(["One.", "  \\@deprecated a\\@b"], TypeScriptText.DescriptionLines("One. \r\n\r\n  @deprecated a@b\n"));
    }

    [Fact]
    public void A_header_line_is_broken_between_words_at_120_columns_and_a_list_item_goes_on_under_its_text()
    {
        // 117 characters and the comment's "// " are 120.
        var fits = new string('a', 58) + " " + new string('b', 58);

        Assert.Equal([""], TypeScriptText.Wrapped(""));
        Assert.Equal([fits], TypeScriptText.Wrapped(fits));
        Assert.Equal([new string('a', 58), new string('b', 59)], TypeScriptText.Wrapped(new string('a', 58) + " " + new string('b', 59)));
        Assert.Equal(["- " + new string('a', 100), "  " + new string('b', 100)], TypeScriptText.Wrapped("- " + new string('a', 100) + " " + new string('b', 100)));
    }

    /// <summary>What <paramref name="module"/> exports, once <c>tsc</c> has accepted it under the generated modules' settings, as JSON with its names sorted.</summary>
    private static JsonElement CompiledAndLoaded(string module)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the comments, keys and strings were not compiled");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, and whose package makes a .ts file a module to Node.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module);
            File.WriteAllText(Path.Combine(folder, "tsconfig.json"), """{ "extends": "../../tsconfig.nodenext.json", "include": ["*.ts"] }""");
            File.WriteAllText(Path.Combine(folder, "read.mjs"), "console.log(JSON.stringify({ ...(await import('./module.ts')) }))\n");
            var tsc = Path.Combine(RepositoryPaths.EmitCheck, "node_modules", "typescript", "bin", "tsc");
            Assert.True(EmitCheckPackage.TryRun("node", [tsc, "--noEmit", "-p", "."], folder, out var output, out var why), $"tsc rejected the module ({why}):\n{output}\n{module}");
            Assert.True(EmitCheckPackage.TryRun("node", ["read.mjs"], folder, out output, out why), $"The module did not load ({why}):\n{output}");
            using var json = JsonDocument.Parse(output);
            return json.RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
