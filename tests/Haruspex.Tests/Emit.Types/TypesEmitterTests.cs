using Haruspex.Emit.Types;
using Haruspex.Emit.Types.Lowering;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Types;

/// <summary>
/// What a module of plain types says in its comments, which are all that tells a reader what its types can't; and that nothing in
/// it is code. Its types are compared with the Zod module's in <see cref="TypesAgainstZodTests"/> and for every fixture.
/// </summary>
public class TypesEmitterTests
{
    /// <summary>What every date with a day says where it is sent: outside UTC, the driver's own type stores another moment than the text's.</summary>
    private const string AsText = "Send it as text, not as the driver's own type, which reads it in the process's time zone and may move it without an error.";

    private static string Module(string tables, string procedures) =>
        TypesEmitter.Emit(InferProcedure.Infer("depot.*", ("schema.sql", "CREATE SCHEMA depot;"), ("tables.sql", tables), ("procedures.sql", procedures))).Expected();

    [Fact]
    public void The_header_says_that_nothing_in_the_module_checks_a_value() =>
        Assert.Contains("// Types only: nothing here checks a value, sent or received.", Module("CREATE TABLE depot.a (id int NOT NULL);", "CREATE PROCEDURE depot.p AS SELECT a.id FROM depot.a AS a;"), StringComparison.Ordinal);

    /// <summary>Every declaration is a type, so that the module compiles to nothing and needs nothing installed but TypeScript.</summary>
    [Fact]
    public void Every_fixture_s_module_is_types_alone()
    {
        foreach (var fixture in Fixture.All)
        {
            var module = TypesEmitter.Emit(fixture.Ir).Expected();
            var declared = module.Split('\n').Where(l => l.Length > 0 && char.IsAsciiLetter(l[0])).Select(l => string.Join(' ', l.Split(' ').Take(l.StartsWith("export", StringComparison.Ordinal) || l.StartsWith("import", StringComparison.Ordinal) ? 2 : 1))).Distinct();
            Assert.Subset(new HashSet<string>(StringComparer.Ordinal) { "export type", "export interface", "import type", "type", "interface" }, declared.ToHashSet(StringComparer.Ordinal));
        }
    }

    /// <summary>A set whose values the server compares by collation: the type is the string, and the comment lists what the set holds.</summary>
    [Fact]
    public void A_value_set_no_type_can_hold_is_listed_in_the_comment()
    {
        var module = Module(
            "CREATE TABLE depot.gate (id int NOT NULL, state varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (state IN ('open', 'shut')));",
            "CREATE PROCEDURE depot.gates @state varchar(10) AS SELECT g.state FROM depot.gate AS g WHERE g.state = @state;");

        Assert.Contains("  state: string\n", module, StringComparison.Ordinal);
        Assert.Contains("\"open\"", module, StringComparison.Ordinal);
        Assert.Contains("\"shut\"", module, StringComparison.Ordinal);
    }

    /// <summary>
    /// A description is the database's text, where anything may be written: it can't end its comment early, and an <c>@</c> in it is
    /// no tag, which an editor acts on and a tool that compiles checks from tags would read as one.
    /// </summary>
    [Fact]
    public void A_description_can_neither_end_its_comment_nor_write_a_tag()
    {
        var module = Module(
            """
            CREATE TABLE depot.tag (id int NOT NULL, code varchar(10) NOT NULL);
            GO
            EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Ends */ here. @maxLength 3
            @deprecated', @level0type = N'SCHEMA', @level0name = N'depot', @level1type = N'TABLE', @level1name = N'tag', @level2type = N'COLUMN', @level2name = N'code';
            """,
            "CREATE PROCEDURE depot.tags AS SELECT t.code FROM depot.tag AS t;");

        Assert.Contains("   * Ends *\\/ here. \\@maxLength 3\n   * \\@deprecated\n", module, StringComparison.Ordinal);
    }

    /// <summary>No comment of haruspex's own holds a tag but <c>@internal</c>, in a module of any fixture: a parameter's name is never written as SQL writes it.</summary>
    [Fact]
    public void No_comment_holds_a_tag()
    {
        foreach (var fixture in Fixture.All)
        {
            var comments = TypesEmitter.Emit(fixture.Ir).Expected().Split('\n').Where(l => l.TrimStart().StartsWith('*') || l.TrimStart().StartsWith("/**", StringComparison.Ordinal));
            Assert.DoesNotContain(comments, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"(^|\s)@(?!internal\b)[A-Za-z]"));
        }
    }

    /// <summary>
    /// A field that is a string of a set in one variant of a union and something else in another: the comment says the set is one
    /// form's, since the type can't say which variant applies.
    /// </summary>
    [Fact]
    public void A_note_about_one_variant_or_one_item_says_so()
    {
        var state = new IrScalar(IrScalarKind.String, null, "varchar(10)")
        {
            Facets = new IrFacets { Values = new IrValueSet([new IrValue("open", IsString: true), new IrValue("shut", IsString: true)], new IrCanonicalMatch("fold", new IrFold("", [new("O", "Oo")])), []) },
        };
        const string Set = "It is one of \"open\", \"shut\", as the database compares strings: its case, accents or trailing spaces may differ.";
        var types = new TypeLowering(new Dictionary<string, IrObjectType>(), IrTypeGraph.Of(new IrDocument(new IrSource("tsql"), [], new Dictionary<string, IrObjectType>(), [])), name => name);

        Assert.Equal([Set], Notes(state));
        Assert.Equal(["In one of its forms: " + Set], Notes(new IrUnion([state, new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int")])));
        Assert.Equal(["In one of its forms: " + Set, "In one of its forms: A GUID."], Notes(new IrUnion([state, new IrScalar(IrScalarKind.Uuid, null, "uniqueidentifier")])));
        Assert.Equal(["Each item: " + Set], Notes(new IrArray(state)));
        Assert.Equal([Set], Unions.Nullable(types.Type(state, IrEncoding.Json), true).Notes());

        IReadOnlyList<string> Notes(IrType type) => types.Type(type, IrEncoding.Json).Notes();
    }

    /// <summary>
    /// What a caller sends is changed without an error as a parameter and in a table-valued parameter's row alike, so the comment
    /// says so on both. In JSON it is the procedure's to decide. What a
    /// JavaScript number can't keep is lost wherever it is sent.
    /// </summary>
    [Theory]
    [InlineData("int", "A fraction may be dropped without an error.")]
    [InlineData("decimal(9,2)", "A value with more may lose them without an error.")]
    [InlineData("money", "A value with more may lose them without an error. It holds 19 digits, and a JavaScript number is sure to keep only 15. Send it as text with no exponent: the driver's own type for it may change the number without an error.")]
    [InlineData("varchar(10)", "A character its collation's code page lacks may be replaced without an error.")]
    [InlineData("date", "date: text such as 2026-11-16. " + AsText)]
    [InlineData("time(0)", "in whole seconds. A finer fraction may be rounded without an error.")]
    [InlineData("datetime2(0)", "A finer fraction may be rounded, and an offset dropped, without an error. " + AsText)]
    [InlineData("datetimeoffset(0)", "A finer fraction may be rounded, and a missing offset taken as zero, without an error. " + AsText)]
    [InlineData("datetime", "Any other may be rounded without an error, and an offset such as +05:30 is refused. " + AsText)]
    [InlineData("smalldatetime", "Seconds may be rounded without an error, and an offset such as +05:30 is refused. " + AsText)]
    public void A_parameter_s_and_a_row_s_silent_changes_are_said_alike(string declared, string effect)
    {
        var module = Module(
            $"CREATE TYPE depot.rows AS TABLE (sent {declared} NOT NULL);",
            $"CREATE PROCEDURE depot.p @one {declared}, @many depot.rows READONLY AS SELECT 1 AS x;");
        var lines = module.Split('\n');

        Assert.EndsWith(effect + " */", lines[Array.FindIndex(lines, l => l.StartsWith("  one", StringComparison.Ordinal)) - 1], StringComparison.Ordinal);
        Assert.EndsWith(effect + " */", lines[Array.FindIndex(lines, l => l.StartsWith("  sent", StringComparison.Ordinal)) - 1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_too_long_is_said_to_be_cut_short_only_where_it_is()
    {
        var text = new IrScalar(IrScalarKind.String, null, "nvarchar(5)") { Facets = new IrFacets { Length = new IrLength(5, IsFixed: false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Type, "nvarchar(5)")) } };
        const string Holds = "nvarchar(5): at most 5 UTF-16 code units.";

        Assert.Equal(Holds + " A longer value may be cut short without an error.", ScalarNotes.Sent(text, SentPlace.Parameter));
        Assert.Equal(Holds, ScalarNotes.Sent(text, SentPlace.Column));
        Assert.Equal(Holds, ScalarNotes.Sent(text, SentPlace.Json));
    }

    /// <summary>Text whose bytes depend on a code page is counted after it is sent, so in a row too it may be cut, and one of a byte for each character may not.</summary>
    [Theory]
    [InlineData(IrByteEncoding.SingleByte, false)]
    [InlineData(IrByteEncoding.DoubleByte, true)]
    [InlineData(IrByteEncoding.Utf8, true)]
    [InlineData(IrByteEncoding.Unknown, true)]
    public void A_row_s_text_is_said_to_be_cut_short_where_its_bytes_are_counted_after_it_is_sent(IrByteEncoding encoding, bool cut)
    {
        var text = new IrScalar(IrScalarKind.String, null, "varchar(5)") { Facets = new IrFacets { Length = new IrLength(5, IsFixed: false, IrLengthUnit.Bytes, encoding, new IrFactSource(IrFactSourceKind.Type, "varchar(5)")) } };

        Assert.Equal(cut, ScalarNotes.Sent(text, SentPlace.Column)!.Contains("A longer value may be cut short without an error.", StringComparison.Ordinal));
        Assert.DoesNotContain("cut short", ScalarNotes.Sent(text, SentPlace.Json), StringComparison.Ordinal);
    }

    /// <summary>Of 15 digits or fewer a number keeps every one, and a value in JSON may lose more without the server's doing.</summary>
    [Fact]
    public void A_decimal_s_digits_are_said_only_where_a_number_can_t_keep_them()
    {
        static IrScalar Decimal(int precision) => new(IrScalarKind.Number, IrFormat.Decimal, $"decimal({precision},2)") { Facets = new IrFacets { Digits = new IrDigits(precision, 2, new IrFactSource(IrFactSourceKind.Type, "decimal")) } };

        Assert.DoesNotContain("digits", ScalarNotes.Sent(Decimal(15), SentPlace.Parameter), StringComparison.Ordinal);
        Assert.All(Enum.GetValues<SentPlace>(), place => Assert.Contains("It holds 16 digits", ScalarNotes.Sent(Decimal(16), place), StringComparison.Ordinal));
    }

    /// <summary>
    /// An <c>OUTPUT</c> parameter comes back as what it is bound as, so one whose comment says to send it as text has a type that
    /// holds only of the other binding, and says so; one of any other type doesn't.
    /// </summary>
    [Theory]
    [InlineData("datetime2(0)", "Date", "A Date only where the parameter is bound as the driver's own type: bound as text, it comes back as text, which for datetime and smalldatetime has no seconds.")]
    [InlineData("time(0)", "Date", "A Date only where the parameter is bound as the driver's own type: bound as text, it comes back as text, which for datetime and smalldatetime has no seconds.")]
    [InlineData("money", "number", "A number only where the parameter is bound as the driver's own type: bound as text, it comes back as text, which for money has only two places.")]
    [InlineData("decimal(15,2)", "number", null)]
    [InlineData("int", "number", null)]
    public void An_output_parameter_to_send_as_text_says_what_comes_back(string declared, string type, string? note)
    {
        var module = Module("CREATE TABLE depot.a (id int NOT NULL);", $"CREATE PROCEDURE depot.p @v {declared} OUTPUT AS SET @v = NULL;");

        Assert.Contains($"{(note is null ? "{\n" : $"  /** {note} */\n")}  v: {type} | null\n", module, StringComparison.Ordinal);
        Assert.Equal(note is not null, module.Contains("comes back with the results, as text if it is bound as text.", StringComparison.Ordinal));
    }

    [Fact]
    public void JSON_a_caller_writes_of_known_content_says_the_json_type_s_limits_only_where_it_may_pass_one()
    {
        const string Limits = "or one past 1e28, and stores a few from 1e21 up, such as 3.8e+22, as a slightly different number. It refuses a scalar at the top, more than 128 levels of nesting and a key of more than 7998 bytes. */";

        Assert.Contains(Limits, Module("", "CREATE PROCEDURE depot.p @j json AS SELECT extra FROM OPENJSON(@j) WITH (extra nvarchar(max) AS JSON);"), StringComparison.Ordinal);
        var closed = Module("", "CREATE PROCEDURE depot.p @j json AS SELECT id FROM OPENJSON(@j) WITH (id int);");
        Assert.Contains("or one past 1e28, and stores a few from 1e21 up, such as 3.8e+22, as a slightly different number. */", closed, StringComparison.Ordinal);
        Assert.DoesNotContain("128 levels", closed, StringComparison.Ordinal);
    }

    /// <summary>A table type's column of <c>json</c> is of the type as a parameter is, so the same is said of its text.</summary>
    [Fact]
    public void Json_text_a_caller_writes_says_what_the_json_type_refuses_and_changes_as_a_parameter_and_in_a_row()
    {
        var module = Module("CREATE TYPE depot.docs AS TABLE (sent json NOT NULL);", "CREATE PROCEDURE depot.p @one json, @many depot.docs READONLY AS SELECT 1 AS x;");

        Assert.Equal(2, module.Split('\n').Count(l => l.Contains("The json type refuses text that isn't JSON", StringComparison.Ordinal) && l.Contains("keeps only the first of two keys written alike. */", StringComparison.Ordinal)));
    }
}
