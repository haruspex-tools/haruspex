using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A decimal a caller sends is taken exactly where the text of its double is in its type's range, in the Zod module and the Valibot
/// one, while a result's keeps the bound at its nearest double, so that no value the server can return is refused: the doubles about
/// each type's greatest value, either side of zero, run in Node against the pinned libraries.
/// Why: docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md.
/// </summary>
public class SentDecimalBoundsTests
{
    private static readonly IrFactSource Type = new(IrFactSourceKind.Type, "t");

    /// <summary>Each type's digits and range: the decimals of every size that matters here, and money.</summary>
    private static readonly (string Sql, int Precision, int Scale, string Min, string Max)[] Types =
    [
        .. new (int Precision, int Scale)[] { (5, 2), (15, 0), (15, 7), (15, 15), (16, 0), (16, 8), (16, 16), (17, 2), (18, 6), (19, 4), (20, 10), (23, 0), (28, 14), (38, 0), (38, 2), (38, 19), (38, 30), (38, 37), (38, 38) }
            .Select(d => ($"decimal({d.Precision},{d.Scale})", d.Precision, d.Scale, "-" + Greatest(d.Precision, d.Scale), Greatest(d.Precision, d.Scale))),
        ("money", 19, 4, "-922337203685477.5808", "922337203685477.5807"),
    ];

    private static string Greatest(int precision, int scale) =>
        scale == 0 ? new string('9', precision) : (precision == scale ? "0" : new string('9', precision - scale)) + "." + new string('9', scale);

    private static IrScalar Scalar((string Sql, int Precision, int Scale, string Min, string Max) type) => new(IrScalarKind.Number, IrFormat.Decimal, type.Sql, new IrFacets(
        Digits: new IrDigits(type.Precision, type.Scale, Type), Min: new IrBound(type.Min, true, Type), Max: new IrBound(type.Max, true, Type)));

    private static string Name(int i) => $"T{i.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// For each type, a procedure that takes it as a parameter; one that reads it from a parameter's JSON; and one that returns it as
    /// JSON, in a row type of the inferred one's shape.
    /// </summary>
    private static IrDocument Document()
    {
        var objects = new List<IrObject>();
        var types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
        foreach (var (type, i) in Types.Select((t, i) => (t, i)))
        {
            var field = new IrField("v", Scalar(type), IrPresence.Always, []);
            types[$"{Name(i)}Read"] = new([field]);
            types[$"{Name(i)}Row"] = new([field]);
            objects.Add(new($"s.{Name(i)}Take", $"{Name(i)}Take", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@v", Scalar(type), false, new IrPassedIn())], []));
            objects.Add(new($"s.{Name(i)}Read", $"{Name(i)}Reading", IrObjectKind.Procedure, "p.sql:1:1",
                [new IrParameter("@v", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn()) { InferredContent = new IrRef($"{Name(i)}Read") }], []));
            objects.Add(new($"s.{Name(i)}Give", $"{Name(i)}Give", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrArray(new IrRef($"{Name(i)}Row")), [])]));
        }

        return new IrDocument(new IrSource("tsql"), [.. objects], types, []);
    }

    /// <summary>The doubles about <paramref name="bound"/>: its nearest, and four either side.</summary>
    private static IEnumerable<double> About(string bound)
    {
        var value = double.Parse(bound, NumberStyles.Float, CultureInfo.InvariantCulture);
        for (var i = 0; i < 4; i++)
            value = Math.BitDecrement(value);
        for (var i = 0; i < 9; i++, value = Math.BitIncrement(value))
            yield return value;
    }

    /// <summary>The number <paramref name="text"/> writes, in units of 10^-<paramref name="scale"/>, or null when it has more places.</summary>
    private static BigInteger? Units(string text, int scale)
    {
        var parts = text.Split('E');
        var exponent = parts.Length == 1 ? 0 : int.Parse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var point = parts[0].IndexOf('.', StringComparison.Ordinal);
        var places = point < 0 ? 0 : parts[0].Length - point - 1;
        var digits = BigInteger.Parse(parts[0].Replace(".", "", StringComparison.Ordinal), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var shift = exponent - places + scale;
        if (shift >= 0)
            return digits * BigInteger.Pow(10, shift);
        var whole = BigInteger.DivRem(digits, BigInteger.Pow(10, -shift), out var rest);
        return rest.IsZero ? whole : null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_number_sent_is_taken_exactly_where_its_text_is_in_the_type_s_range_and_a_result_s_is_never_refused_at_its_bound(bool valibot)
    {
        var cases = new JsonArray();
        var (taken, refused) = (0, 0);
        foreach (var (type, i) in Types.Select((t, i) => (t, i)))
        {
            foreach (var value in About(type.Min).Concat(About(type.Max)))
            {
                var held = Units(value.ToString("R", CultureInfo.InvariantCulture), type.Scale) is { } units && units >= Units(type.Min, type.Scale) && units <= Units(type.Max, type.Scale);
                taken += held ? 1 : 0;
                refused += held ? 0 : 1;
                cases.Add(ZodVerdictTests.Case("schema", Parameters($"{Name(i)}Take"), value, held));
                cases.Add(ZodVerdictTests.Case("schema", Schema($"{Name(i)}Read"), value, held));
            }

            // What the server returns at the ends of its range, as JSON.parse reads it, and as a caller reads it in a shared shape.
            foreach (var end in new[] { type.Min, type.Max })
                cases.Add(ZodVerdictTests.Case("schema", Schema($"{Name(i)}Row"), double.Parse(end, NumberStyles.Float, CultureInfo.InvariantCulture), true));
        }

        Assert.True(taken > 100 && refused > 100, $"{taken} taken and {refused} refused, too few of one to say anything.");
        ZodVerdictTests.Verdicts("module.ts", (valibot ? ValibotEmitter.Emit(Document()) : ZodEmitter.Emit(Document())).Expected(), cases);

        string Schema(string name) => valibot ? ValibotModule.SchemaOf(name) : ZodModule.SchemaOf(name);
        string Parameters(string name) => valibot ? ValibotModule.SchemaOf(ValibotModule.ParametersOf(name)) : ZodModule.SchemaOf(ZodModule.ParametersOf(name));
    }

    /// <summary>
    /// A declared type that a result returns too has one schema, so it keeps the result's bound at the nearest double: the server may
    /// return a value that rounds to it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_declared_type_a_result_shares_takes_the_greatest_value_the_server_can_return(bool valibot)
    {
        var types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
        var cases = new JsonArray();
        foreach (var (type, i) in Types.Select((t, i) => (t, i)))
        {
            types[Name(i)] = new([new IrField("v", Scalar(type), IrPresence.Always, [])]);
            foreach (var end in new[] { type.Min, type.Max })
                cases.Add(ZodVerdictTests.Case("schema", valibot ? ValibotModule.SchemaOf(Name(i)) : ZodModule.SchemaOf(Name(i)), double.Parse(end, NumberStyles.Float, CultureInfo.InvariantCulture), true));
        }

        var document = new IrDocument(
            new IrSource("tsql"),
            [.. types.Keys.Select(t => new IrObject($"s.{t}", $"{t}Echo", IrObjectKind.Procedure, "p.sql:1:1",
                [new IrParameter("@v", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn()) { Content = new IrRef(t) }],
                [new IrResult(IrEncoding.Json, new IrRef(t), [])]))],
            types,
            []);

        ZodVerdictTests.Verdicts("module.ts", (valibot ? ValibotEmitter.Emit(document) : ZodEmitter.Emit(document)).Expected(), cases);
    }
}
