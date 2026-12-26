using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What the generated schemas take of a number and a boolean at a key read as text and as another type: what some read of it keeps
/// (<see cref="IrTextLimit"/>, decision 0253).
/// </summary>
public partial class ParameterReadTests
{
    /// <summary>A key read as <paramref name="first"/>, and as <paramref name="second"/> only where a flag says so.</summary>
    private static IrDocument Twice(string first, string second) => InferProcedure.Infer(
        "dbo.take",
        ("take.sql", $"""
            CREATE PROCEDURE dbo.take @j nvarchar(max), @more bit = 0 AS
            SELECT c FROM OPENJSON(@j) WITH (c {first} '$.code');
            IF @more = 1 SELECT d FROM OPENJSON(@j) WITH (d {second} '$.code');
            """));

    [Theory]
    [InlineData("varchar(3)", "int", "12, -12, 1.5, 1234567, 2147483647", "1.005, 12345678901, true, false")]
    [InlineData("int", "varchar(3)", "12, 1.5, 1234567", "1.005, 12345678901, true")]
    [InlineData("varchar(4)", "bigint", "true, 1.25, 12345678901", "false, 1.005")]
    [InlineData("nvarchar(3)", "uniqueidentifier", "12, 1.5", "1234, 1234567, true")]
    [InlineData("varchar(3)", "decimal(5,2)", "999.99, 1.5", "1.005, 1234, 1234567, true")]
    [InlineData("varchar(3)", "money", "1234.5, 12345678901", "true, 1e21")]
    [InlineData("varchar(3)", "bit", "true, false, 1234567, 1.005", "")]
    [InlineData("varchar(3)", "float", "1234567, 1.005", "true, false")]
    [InlineData("varchar(3)", "date", "20240131", "true, false")]
    [InlineData("varchar(3)", "varbinary(20)", "true, false, 1234", "")]
    [InlineData("varchar(3)", "varchar(10)", "true, false, 1234567890", "12345678901")]
    [InlineData("varchar(3)", "nvarchar(max)", "true, false, 12345678901", "")]
    [InlineData("varchar", "int", "1, 1234567", "1.5, true")]
    [InlineData("int", "bigint", "12, 12345678901, 0.5", "true")]
    public void A_number_or_a_boolean_no_read_of_its_key_keeps_is_refused_and_one_a_read_keeps_is_taken(string first, string second, string taken, string refused)
    {
        var values = taken.Split(", ").Select(v => (Value: v, Taken: true)).Concat(refused.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(v => (Value: v, Taken: false))).ToList();
        var document = Twice(first, second);

        foreach (var valibot in new[] { false, true })
        {
            var says = WrittenJsonSchemas.Says(document, valibot, [.. values.Select(v => $"{{ code: {v.Value} }}")]);
            Assert.Equal(values, values.Zip(says, (v, issues) => (v.Value, issues.Count == 0)));
        }
    }

    [Fact]
    public void Each_target_writes_what_the_reads_of_a_key_keep()
    {
        var document = Twice("varchar(4)", "int");

        Assert.Contains(
            """code: z.union([z.string(), z.int32(), z.number().refine((value) => String(value).length <= 4, { error: "A number of more than 4 characters, which varchar(4) doesn't keep whole" }), z.literal(true)]).nullable().optional()""",
            ZodEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("v.check((value) => String(value).length <= 4,", ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("v.literal(true)", ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("code?: string | number | true | null", TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains(
            "Read as varchar(4), which doesn't keep a number of more than 4 characters whole, unless it is one that int holds; that isn't checked here.",
            JsonSchemaEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.Contains("code?: string | number | null", TypesEmitter.Emit(Twice("varchar(3)", "int")).Expected(), StringComparison.Ordinal);
    }

    /// <summary>Where two databases read the key differently its reads aren't said, and the string beside the number, which has no length, sets no limit.</summary>
    [Fact]
    public void A_key_whose_reads_are_not_said_takes_any_number()
    {
        var combined = IrCombination.Of(Twice("varchar(3)", "int"), Twice("varchar(4)", "int"), new IrFitOptions()).Document;

        Assert.All(WrittenJsonSchemas.Says(combined, valibot: false, "{ code: 1.005 }", "{ code: true }"), Assert.Empty);
    }

    /// <summary>
    /// Two objects at one place, told apart by what the object under the same key of each holds, so that key is written again in the first's variant:
    /// what it is read as holds it there too. Inference gives one object at a place, so the document is built by hand, as another writer of the IR may.
    /// </summary>
    [Fact]
    public void A_key_written_again_to_tell_two_objects_apart_is_held_to_its_reads()
    {
        static IrObjectType Holding(string key, IrType type, params IrKeyRead[] reads) =>
            new([new IrField(key, type, IrPresence.Optional, []) { Reads = [.. reads] }]);
        var any = new IrUnion([new IrScalar(IrScalarKind.String, null, null), new IrScalar(IrScalarKind.Number, null, null), new IrScalar(IrScalarKind.Boolean, null, null), new IrRef("Left")]);
        var text = new IrScalar(IrScalarKind.String, null, "varchar(3)", new IrFacets(Length: new IrLength(3, false, IrLengthUnit.Bytes, IrByteEncoding.SingleByte, new IrFactSource(IrFactSourceKind.Type, "varchar(3)"))));
        var number = new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int");
        var document = WrittenJsonSchemas.Document(new IrUnion([new IrRef("First"), new IrRef("Second")]), inferred: true, "nvarchar(max)",
            ("First", Holding("code", any, new IrKeyRead(IrKeyReadBy.WithColumn, text), new IrKeyRead(IrKeyReadBy.WithColumn, number))),
            ("Second", Holding("code", new IrRef("Right"))),
            ("Left", Holding("x", number)),
            ("Right", Holding("y", number)));

        foreach (var valibot in new[] { false, true })
        {
            var says = WrittenJsonSchemas.Says(document, valibot, "{ code: 1234567 }", "{ code: 1.5 }", "{ code: 1.005 }", "{ code: true }");
            Assert.Equal([true, true, false, false], says.Select(issues => issues.Count == 0));
        }

        Assert.DoesNotContain("boolean", TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }
}
