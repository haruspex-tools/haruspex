using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.TypeScript;

/// <summary>
/// What a sent string's comment says of a character that is replaced, which no check refuses. A table type's column is sent as <c>nvarchar</c>, so it
/// loses only what its own code page lacks, and what its schema can't count is refused or cut by the server.
/// </summary>
public class SentTextNotesTests
{
    private static IrScalar Text(string sql, int? length, IrByteEncoding encoding) =>
        new(IrScalarKind.String, null, sql, length is { } n ? new IrFacets(new IrLength(n, IsFixed: false, IrLengthUnit.Bytes, encoding, new IrFactSource(IrFactSourceKind.Type, sql))) : null);

    [Theory]
    [InlineData(IrByteEncoding.SingleByte, true)]
    [InlineData(IrByteEncoding.DoubleByte, false)]
    [InlineData(IrByteEncoding.Unknown, true)]
    public void A_table_type_s_column_is_said_to_give_the_nearest_character_for_one_its_own_code_page_lacks(IrByteEncoding encoding, bool quotes)
    {
        var note = SentTextNotes.Of(Text("varchar(12)", 12, encoding), inTable: true, escaped: false);

        Assert.DoesNotContain("database", note, StringComparison.Ordinal);
        Assert.EndsWith($"arrives as the nearest one it has{(quotes ? ", which may be a quotation mark" : "")}, or as ?, without an error.", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IrByteEncoding.DoubleByte)]
    [InlineData(IrByteEncoding.Unknown)]
    public void A_column_whose_bytes_the_schema_can_t_count_is_said_to_be_cut_where_it_is(IrByteEncoding encoding)
    {
        var note = SentTextNotes.Of(Text("varchar(12)", 12, encoding), inTable: true, escaped: false);

        Assert.Contains(
            "its function sends it as nvarchar, and the server refuses it. But blanks at its end are cut off, and with the driver's enableAnsiWarnings false the value is cut short, both without an error.",
            note,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Text_of_a_utf_8_length_loses_nothing(bool inTable) =>
        Assert.Null(SentTextNotes.Of(Text("varchar(12)", 12, IrByteEncoding.Utf8), inTable, escaped: false));

    [Fact]
    public void A_max_column_is_said_to_lose_only_what_its_own_code_page_lacks()
    {
        var note = SentTextNotes.Of(Text("varchar(max)", null, IrByteEncoding.Unknown), inTable: true, escaped: false);

        Assert.StartsWith("varchar(max) holds only its collation's code page", note, StringComparison.Ordinal);
        Assert.DoesNotContain("database", note, StringComparison.Ordinal);
    }

    /// <summary>JSON's string values are escaped, so what is said of a character that is replaced is said of its keys alone (<see cref="SentTextNotes.OfKeys"/>); the text may still be too long.</summary>
    [Theory]
    [InlineData(null, IrByteEncoding.Unknown)]
    [InlineData(60, IrByteEncoding.SingleByte)]
    [InlineData(60, IrByteEncoding.DoubleByte)]
    [InlineData(60, IrByteEncoding.Unknown)]
    public void The_text_of_escaped_json_is_not_said_to_lose_a_character_beside_what_its_keys_note_says(int? length, IrByteEncoding encoding) =>
        Assert.DoesNotContain("replace", SentTextNotes.Of(Text(length is null ? "varchar(max)" : "varchar(60)", length, encoding), inTable: false, escaped: true) ?? "", StringComparison.Ordinal);

    private static readonly IrScalar Word = new(IrScalarKind.String, null, null);

    /// <summary>For each kind of type, whether a key its schema lets through may be past ASCII. A key wrongly said to be safe is lost without a word, so every kind the IR has is asked about.</summary>
    private static readonly (IrType Type, bool MayLose)[] Contents =
    [
        (Word, false),
        (new IrJsonText(new IrAnyJson()), false), // A string there, escaped whole.
        (new IrArray(new IrRef("Plain")), false),
        (new IrArray(new IrRef("Named")), true),
        (new IrTuple([new IrElement(Word, []), new IrElement(new IrRef("Plain"), [])]), false),
        (new IrTuple([new IrElement(Word, []), new IrElement(new IrRef("Named"), [])]), true),
        (new IrUnion([Word, new IrRef("Plain")]), false),
        (new IrUnion([Word, new IrRef("Named")]), true),
        (new IrRef("Plain"), false),
        (new IrRef("Named"), true),
        (new IrRef("HoldsNamed"), true),
        (new IrRef("Open"), true),
        (new IrRef("Tree"), false),
        (new IrRef("NamedTree"), true),
        (new IrRef("NotDeclared"), true),
        (new IrRecord(Word, []), true),
        (new IrAnyJson(), true),
        (new IrImport("NoteSchema", "./note.js"), true),
        (new IrUnknownType(IrUnknownReason.UnsupportedExpression), true),
    ];

    private static readonly Dictionary<string, IrObjectType> Types = new(StringComparer.Ordinal)
    {
        ["Plain"] = Object(("name", Word)),
        ["Named"] = Object(("name", Word), ("\u540d", Word)),
        ["HoldsNamed"] = Object(("inner", new IrArray(new IrRef("Named")))),
        ["Open"] = Object(("name", Word)) with { Open = true },
        ["Tree"] = Object(("branches", new IrArray(new IrRef("Tree")))),
        ["NamedTree"] = Object(("branches", new IrArray(new IrRef("NamedTree"))), ("caf\u00e9", Word)),
    };

    private static IrObjectType Object(params (string Name, IrType Type)[] fields) => new([.. fields.Select(f => new IrField(f.Name, f.Type, IrPresence.Always, []))]);

    [Fact]
    public void A_key_is_said_to_lose_a_character_unless_every_key_is_listed_and_ascii() =>
        Assert.Equal(Contents.Select(c => $"{c.Type}: {c.MayLose}"), Contents.Select(c => $"{c.Type}: {SentTextNotes.OfKeys(c.Type, Types) is not null}"));

    [Fact]
    public void Every_kind_of_type_the_IR_has_is_asked_about() =>
        Assert.Equal(
            typeof(IrType).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(IrType)) && !t.IsAbstract).Select(t => t.Name).Order(StringComparer.Ordinal),
            Contents.Select(c => c.Type.GetType().Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("varchar(max)", true)]
    [InlineData("varchar(60)", true)]
    [InlineData("nvarchar(max)", false)]
    public void Both_modules_say_it_of_json_a_varchar_is_sent(string sql, bool said)
    {
        var document = WrittenJsonSchemas.Document(new IrRecord(Word, []), sql: sql);

        Assert.Equal(said, ZodEmitter.Emit(document).Expected().Contains("A key is sent as written", StringComparison.Ordinal));
        Assert.Equal(said, ValibotEmitter.Emit(document).Expected().Contains("A key is sent as written", StringComparison.Ordinal));
    }
}
