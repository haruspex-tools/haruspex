using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A procedure's parameters as a strict schema of what may be sent, on hand-built IR: each value checked against its declared
/// type's facts, since SQL Server cuts short or rounds one outside them without an error (decision 0054), and a date and time
/// as the ISO 8601 string the server converts exactly (decision 0055).
/// </summary>
public class ZodParametersTests
{
    private static readonly IrFactSource Type = new(IrFactSourceKind.Type, "t");

    private static IrDocument Procedure(params IrParameter[] parameters) => new(
        new IrSource("tsql"),
        [new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [.. parameters], [])],
        new Dictionary<string, IrObjectType>(),
        []);

    private static IrParameter Parameter(IrType type, bool hasDefault = false, bool output = false, string name = "@v") =>
        new(name, type, hasDefault, output ? new IrPassedOut() : new IrPassedIn());

    private static string Emitted(params IrParameter[] parameters) => ZodEmitter.Emit(Procedure(parameters)).Expected();

    /// <summary>The schema of <c>v</c>, the one parameter, without the <c>.nullable()</c> every parameter has.</summary>
    private static string Schema(IrType type)
    {
        var match = Regex.Match(Emitted(Parameter(type)), @"\n  v: (.*)\.nullable\(\),\n");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private static IrScalar Text(int length, IrLengthUnit unit = IrLengthUnit.Utf16, bool isFixed = false, IrByteEncoding encoding = IrByteEncoding.Unknown) =>
        new(IrScalarKind.String, null, "nvarchar", new IrFacets(Length: new IrLength(length, isFixed, unit, encoding, Type)));

    [Fact]
    public void The_parameters_are_a_strict_object_named_for_the_procedure()
    {
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"), name: "@is_open"));

        Assert.Contains("\nexport const PParamsSchema = z.strictObject({\n  is_open: z.boolean().nullable(),\n})\n", ts, StringComparison.Ordinal);
        Assert.Contains("\nexport type PParams = z.infer<typeof PParamsSchema>\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_without_parameters_has_no_parameters_schema() =>
        Assert.DoesNotContain("Params", Emitted(), StringComparison.Ordinal);

    [Fact]
    public void A_parameter_the_ir_says_is_refused_null_drops_nullable_and_keeps_optional_for_its_default()
    {
        // Decision 0158: every path a NULL takes ends in an error, so refusing it at the client changes nothing the procedure does.
        // The server still accepts a call that leaves it out, which then fails, so a default keeps .optional().
        EquatableArray<IrRefusal> refused = [new("p.sql:2:24", "THROW 50001")];
        var ts = Emitted(
            Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit")) with { Passing = new IrPassedIn(new IrNullRefused(refused, defaultRefused: false)) },
            Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"), hasDefault: true, name: "@w") with { Passing = new IrPassedIn(new IrNullRefused(refused, defaultRefused: false)) });

        Assert.Contains("\n  v: z.boolean(),\n  w: z.boolean().optional(),\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_parameter_whose_default_is_null_is_required()
    {
        // Decision 0161: left out, it is sent its default, a NULL that fails the call, so neither null nor leaving it out is allowed.
        EquatableArray<IrRefusal> refused = [new("p.sql:2:24", "THROW 50001")];
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"), hasDefault: true) with { Passing = new IrPassedIn(new IrNullRefused(refused, defaultRefused: true)) });

        Assert.Contains("\n  v: z.boolean(),\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_accepted_null_with_a_reason_still_accepts_null()
    {
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit")) with { Passing = new IrPassedIn(new IrNullAccepted([new IrNullReason(IrNullRule.NullAccepted, "p.sql:2:1")])) });

        Assert.Contains("\n  v: z.boolean().nullable(),\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_parameter_accepts_null_and_one_with_a_default_may_be_left_out()
    {
        // An interpreted procedure can't declare a parameter NOT NULL, so null is a value it may be sent.
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"), hasDefault: true));

        Assert.Contains("\n  v: z.boolean().nullable().optional(),\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_parameter_may_be_left_out_and_says_so()
    {
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Number, IrFormat.Int32, "int"), output: true));

        Assert.Matches(@"\n  /\*\* An OUTPUT parameter[^\n]*\*/\n  v: z\.int32\(\)\.nullable\(\)\.optional\(\),\n", ts);
    }

    [Theory]
    [InlineData(false)]
    // A shorter value is padded to a fixed length, so it is a maximum here, not the length every value has.
    [InlineData(true)]
    public void A_string_is_at_most_its_length_in_utf16_code_units(bool isFixed) =>

        // Not .max(20), which Zod counts in code points.
        Assert.Equal(
            "z.string().refine((value) => value.length <= 20, { error: \"More than 20 UTF-16 code units, which nvarchar would cut short\" })",
            Schema(Text(20, IrLengthUnit.Utf16, isFixed)));

    [Theory]
    [InlineData(IrByteEncoding.SingleByte, "code page")]
    [InlineData(IrByteEncoding.DoubleByte, "error 8016")]
    [InlineData(IrByteEncoding.Unknown, "isn't declared")]
    public void A_length_in_bytes_is_checked_in_characters_and_says_what_more_the_server_may_change(IrByteEncoding encoding, string says)
    {
        var ts = Emitted(Parameter(Text(20, IrLengthUnit.Bytes, encoding: encoding)));

        Assert.Matches($@"/\*\* [^\n]*{Regex.Escape(says)}[^\n]*\*/\n  v: z\.string\(\)\.refine\(\(value\) => value\.length <= 20, [^\n]*\)\.nullable\(\),", ts);
    }

    [Fact]
    public void A_length_in_bytes_of_utf8_is_checked_in_bytes_exactly() =>
        Assert.Equal(
            "z.string().refine((value) => new TextEncoder().encode(value).length <= 20, { error: \"More than 20 bytes of UTF-8, which nvarchar would cut short\" })",
            Schema(Text(20, IrLengthUnit.Bytes, encoding: IrByteEncoding.Utf8)));

    [Theory]
    [InlineData("varbinary(16)", false, "z.instanceof(Buffer).check(z.maxLength(16))")]
    // A shorter value sent to binary(16) is padded with zeros, so a fixed length is a maximum too.
    [InlineData("binary(16)", true, "z.instanceof(Buffer).check(z.maxLength(16))")]
    public void A_binary_value_is_a_buffer_of_at_most_its_length(string sql, bool isFixed, string schema) =>
        Assert.Equal(schema, Schema(new IrScalar(IrScalarKind.Bytes, null, sql, new IrFacets(Length: new IrLength(16, isFixed, IrLengthUnit.Bytes, IrByteEncoding.Unknown, Type)))));

    [Fact]
    public void A_binary_value_of_no_length_is_any_buffer() =>
        Assert.Equal("z.instanceof(Buffer)", Schema(new IrScalar(IrScalarKind.Bytes, null, "varbinary(max)")));

    [Fact]
    public void A_string_of_no_length_is_any_string() =>
        Assert.Equal("z.string()", Schema(new IrScalar(IrScalarKind.String, null, "nvarchar(max)")));

    [Fact]
    public void A_decimal_is_held_to_its_range_and_exactly_to_its_places() =>

        // Never .multipleOf, whose tolerance takes 1.0500000000000003 as a multiple of 0.01, which the server rounds.
        Assert.Equal(
            "z.number().min(-999.99).max(999.99).refine((value) => isMultipleOf(value, 1n, -2), { error: \"Not a multiple of 0.01\" })",
            Schema(new IrScalar(IrScalarKind.Number, IrFormat.Decimal, "decimal(5,2)", new IrFacets(
                Digits: new IrDigits(5, 2, Type), Min: new IrBound("-999.99", true, Type), Max: new IrBound("999.99", true, Type)))));

    [Theory]
    [InlineData(38, 0, "z.number().refine((value) => isMultipleOf(value, 1n, 0), { error: \"Not a multiple of 1\" })")]
    [InlineData(38, 38, "z.number().refine((value) => isMultipleOf(value, 1n, -38), { error: \"Not a multiple of 0.00000000000000000000000000000000000001\" })")]
    // A whole decimal a double holds is checked whole, which is exact.
    [InlineData(15, 0, "z.int()")]
    public void A_decimal_s_step_is_its_scale_at_any_precision(int precision, int scale, string schema) =>
        Assert.Equal(schema, Schema(new IrScalar(IrScalarKind.Number, IrFormat.Decimal, $"decimal({precision},{scale})", new IrFacets(Digits: new IrDigits(precision, scale, Type)))));

    [Theory]
    [InlineData(IrFormat.Int32, "z.int32()")]
    [InlineData(IrFormat.Uint8, "z.int().min(0).max(255)")]
    [InlineData(IrFormat.Float, "z.number()")]
    public void A_number_is_held_to_its_format(IrFormat format, string schema) =>
        Assert.Equal(schema, Schema(new IrScalar(IrScalarKind.Number, format, "t")));

    [Fact]
    public void A_floating_point_number_says_it_is_sent_as_the_nearest_value_its_type_holds() =>
        Assert.Matches(@"/\*\* real is binary floating point[^\n]*nearest[^\n]*\*/\n  v: z\.number\(\)\.nullable\(\),", Emitted(Parameter(new IrScalar(IrScalarKind.Number, IrFormat.Float, "real"))));

    [Fact]
    public void A_bigint_is_a_safe_integer_a_bigint_or_a_string_of_its_digits_in_its_range() =>

        // A number past 2^53 is already rounded before the driver sees it, so a wider value is a JavaScript bigint, or the string
        // a rowset hands over.
        Assert.Equal(
            "z.union([z.int(), z.bigint().min(-9223372036854775808n).max(9223372036854775807n), " +
            "z.string().regex(/^-?\\d{1,19}$/).refine((value) => /^-?\\d+$/.test(value) && BigInt(value) >= -9223372036854775808n && BigInt(value) <= 9223372036854775807n, { error: \"Outside the range of bigint\" })])",
            Schema(new IrScalar(IrScalarKind.Number, IrFormat.Int64, "bigint")));

    [Theory]
    [InlineData("date", IrScalarKind.Date, null, @"z.iso.date().refine((value) => value >= ""0001-01-01"", { error: ""Before 0001-01-01, the earliest date"" })")]
    [InlineData("time(0)", IrScalarKind.Time, null, @"z.iso.time().regex(/^\d{2}:\d{2}:\d{2}$/, { error: ""Expected a time(0) such as 08:30:00, in whole seconds"" })")]
    [InlineData("time(3)", IrScalarKind.Time, null, @"z.iso.time().regex(/^\d{2}:\d{2}:\d{2}(\.\d{1,3})?$/, { error: ""Expected a time(3) such as 08:30:00, with at most 3 digits of a second"" })")]
    [InlineData("datetime2(7)", IrScalarKind.Datetime, IrFormat.Local, @"z.iso.datetime({ local: true }).regex(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?$/, { error: ""Expected a datetime2(7) such as 2026-11-16T08:30:00, with at most 7 digits of a second and no offset"" }).refine((value) => value >= ""0001-01-01"", { error: ""Before 0001-01-01, the earliest datetime2"" })")]
    [InlineData("datetimeoffset(0)", IrScalarKind.Datetime, IrFormat.Offset, @"z.iso.datetime({ offset: true }).regex(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(Z|[+-](0\d|1[0-3]):\d{2}|[+-]14:00)$/, { error: ""Expected a datetimeoffset(0) such as 2026-11-16T08:30:00+05:30, in whole seconds and an offset of at most 14:00"" }).refine((value) => value >= ""0001-01-01"", { error: ""Before 0001-01-01, the earliest datetimeoffset"" }).refine((value) => { const instant = Date.parse(value.replace(/^(.{16}):\d{2}(\.\d+)?/, '$1')); return instant >= -62135596800000 && instant < 253402300800000 }, { error: ""Outside the years 1 to 9999 in UTC, the range of datetimeoffset"" })")]
    [InlineData("datetime", IrScalarKind.Datetime, IrFormat.Local, @"z.iso.datetime({ local: true }).regex(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d(\d[037]?)?)?$/, { error: ""Expected a datetime such as 2026-11-16T08:30:00.997, with no offset, in thousandths of a second that end in 0, 3 or 7"" }).refine((value) => value >= ""1753-01-01"", { error: ""Before 1753-01-01, the earliest datetime"" })")]
    [InlineData("smalldatetime", IrScalarKind.Datetime, IrFormat.Local, @"z.iso.datetime({ local: true }).regex(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:00$/, { error: ""Expected a smalldatetime such as 2026-11-16T08:30:00, in whole minutes, with no offset"" }).refine((value) => value >= ""1900-01-01"" && value <= ""2079-06-06T23:59:00"", { error: ""Outside 1900-01-01 to 2079-06-06T23:59:00, the range of smalldatetime"" })")]
    public void A_date_and_time_is_an_iso_string_of_the_form_and_range_its_type_holds_exactly(string sql, IrScalarKind kind, IrFormat? format, string schema) =>
        Assert.Equal(schema, Schema(new IrScalar(kind, format, sql)));

    [Fact]
    public void A_date_and_time_of_a_type_the_emitter_does_not_know_says_its_fraction_may_be_rounded()
    {
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.Datetime, IrFormat.Local, null)));

        Assert.Matches(@"/\*\* [^\n]*rounded[^\n]*\*/\n  v: z\.iso\.datetime\(\{ local: true \}\)\.nullable\(\),", ts);
    }

    [Fact]
    public void A_json_parameter_is_text_checked_for_what_the_json_type_refuses_and_says_so()
    {
        // docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md
        var ts = Emitted(Parameter(new IrJsonText(null)));

        Assert.Matches(@"/\*\* JSON text, sent as it is: [^\n]*Refused before it is sent: [^\n]*The server may refuse text this lets through\.[^\n]*rounds a number written with an exponent[^\n]*\*/\n  v: ", ts);
        Assert.Contains("  v: z.string().refine((text) => jsonTypeRefuses(text) === undefined, { error: (issue) => jsonTypeRefuses(String(issue.input)) }).nullable(),", ts, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(ts, @"\nconst jsonTypeRefuses = "));
        Assert.DoesNotContain("jsonTypeChanges", ts, StringComparison.Ordinal);
    }

    /// <summary>The <c>json</c> type's check of the text sent, as the generated schema writes it.</summary>
    private const string JsonTypeCheck = ".pipe(z.string().refine((text) => jsonTypeChanges(text) === undefined, { error: (issue) => jsonTypeChanges(String(issue.input)) }))";

    [Fact]
    public void A_json_parameter_s_declared_json_is_checked_for_numbers_the_json_type_would_change()
    {
        var ts = Emitted(Parameter(new IrJsonText(null)) with { Content = new IrArray(new IrScalar(IrScalarKind.Number, null, null)) });

        Assert.Contains("  v: z.array(z.number()).transform((value, ctx) => sentJson(value, (message) => ctx.issues.push({ code: 'custom', message, input: value })))" + JsonTypeCheck + ".nullable(),", ts, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(ts, @"\nconst jsonTypeChanges = "));
        Assert.Matches(@"/\*\* JSON the parameter is declared to hold: [^\n]*a number the json type would change or refuse[^\n]*\*/\n  v: ", ts);
    }

    [Fact]
    public void A_json_parameter_s_inferred_json_is_checked_for_numbers_the_json_type_would_change()
    {
        var ts = Emitted(Parameter(new IrJsonText(null)) with { InferredContent = new IrArray(new IrScalar(IrScalarKind.Number, null, null)) });

        Assert.Contains("input: value })))" + JsonTypeCheck + ".nullable(),", ts, StringComparison.Ordinal);
    }

    /// <summary>
    /// A string in JSON the reads give is held to the UTF-16 code units the server keeps, as a parameter of its own is, and never by
    /// <c>.max</c>, which counts code points; one in JSON a schema declares keeps <c>.max</c>, since a JSON Schema's length counts them.
    /// </summary>
    [Fact]
    public void A_string_in_inferred_json_is_held_to_its_code_units_and_a_declared_one_to_its_code_points()
    {
        static IrScalar Text(IrLengthUnit unit, string? sql, IrFactSource from) => new(IrScalarKind.String, null, sql, new IrFacets(Length: new IrLength(5, false, unit, IrByteEncoding.Unknown, from)));
        var text = new IrScalar(IrScalarKind.String, null, "nvarchar(max)");

        var inferred = Emitted(Parameter(text) with { InferredContent = new IrArray(Text(IrLengthUnit.Utf16, "nvarchar(5)", new IrFactSource(IrFactSourceKind.Type, "nvarchar(5)"))) });
        var read = Emitted(Parameter(text) with { InferredContent = new IrArray(Text(IrLengthUnit.Utf16, null, new IrFactSource(IrFactSourceKind.Engine, "JSON_VALUE"))) });
        var declared = Emitted(Parameter(text) with { Content = new IrArray(Text(IrLengthUnit.CodePoints, null, new IrFactSource(IrFactSourceKind.Declared, "tags.schema.json"))) });

        Assert.Contains("""z.array(z.string().refine((value) => value.length <= 5, { error: "More than 5 UTF-16 code units, which nvarchar(5) would cut short" }))""", inferred, StringComparison.Ordinal);
        Assert.Contains("""{ error: "More than 5 UTF-16 code units, which JSON_VALUE reads as NULL" }""", read, StringComparison.Ordinal);
        Assert.Contains("z.array(z.string().max(5))", declared, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("varchar(max)")]
    public void An_nvarchar_or_varchar_parameter_s_json_is_not_checked_for_the_json_type(string sql)
    {
        // Text keeps every number as written (JsonTypeNumberObservationTests): only the json type changes one.
        var ts = Emitted(Parameter(new IrScalar(IrScalarKind.String, null, sql)) with { Content = new IrArray(new IrScalar(IrScalarKind.Number, null, null)) });

        Assert.DoesNotContain("jsonTypeChanges", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_parameter_is_unknown_with_its_reason()
    {
        var ts = Emitted(Parameter(new IrUnknownType(IrUnknownReason.UnsupportedSqlType)));

        Assert.Matches(@"/\*\* Not known \(unsupported-sql-type\)[^\n]*\*/\n  v: z\.unknown\(\),", ts);
    }

    [Fact]
    public void Output_parameters_have_a_schema_of_what_they_hold_as_the_driver_hands_it_over()
    {
        // A bigint comes back as a string and a date as a Date, as in a row; one with a default the caller may leave unbound,
        // and then it doesn't come back.
        var ts = Emitted(
            Parameter(new IrScalar(IrScalarKind.Number, IrFormat.Int64, "bigint"), output: true, name: "@total"),
            Parameter(new IrScalar(IrScalarKind.Date, null, "date"), hasDefault: true, output: true, name: "@until"),
            Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"), name: "@is_open"));

        Assert.Contains(
            "\nexport const POutputSchema = z.object({\n  total: z.string().regex(/^(0|-?[1-9]\\d{0,18})$/).refine((value) => /^-?\\d+$/.test(value) && BigInt(value) >= -9223372036854775808n && BigInt(value) <= 9223372036854775807n, { error: \"Outside the range of bigint\" }).nullable(),\n  until: z.date().nullable().optional(),\n})\n" +
            "export type POutput = z.infer<typeof POutputSchema>\n",
            ts,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_without_output_parameters_has_no_output_schema() =>
        Assert.DoesNotContain("Output", Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"))), StringComparison.Ordinal);

    [Fact]
    public void The_parameters_schema_comes_before_the_results_schema() =>
        Assert.Matches(@"PParamsSchema = [\s\S]*PSchema = ", Emitted(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"))));

    [Fact]
    public void A_name_the_parameters_schema_would_take_is_refused()
    {
        var document = Procedure(Parameter(new IrScalar(IrScalarKind.Boolean, null, "bit"))) with
        {
            Types = new Dictionary<string, IrObjectType> { ["PParams"] = new([]) },
        };

        var refusal = Assert.Single(ZodEmitter.Emit(document).Diagnostics);
        Assert.Equal(TypeScriptCodes.ParametersNameTaken, refusal.Code);
    }

    // ---- vectors ------------------------------------------------------------------------------------------------------

    /// <summary>A <c>vector(n)</c> parameter as inference gives it: JSON text of exactly n reals, each within what the server keeps.</summary>
    private static IrJsonText Vector(int n)
    {
        var from = new IrFactSource(IrFactSourceKind.Type, "real");
        var real = new IrScalar(IrScalarKind.Number, IrFormat.Float, "real", new IrFacets(
            Min: new IrBound("-340282356779733623858607532500980858880", true, from),
            Max: new IrBound("340282356779733623858607532500980858880", true, from)));
        return new IrJsonText(new IrArray(real) { MinItems = n, MaxItems = n });
    }

    [Fact]
    public void A_vector_parameter_takes_its_array_of_reals_and_sends_its_json_text()
    {
        // Decision 0188: the value is checked, then sent as JSON.stringify writes it, as declared JSON is (decision 0143). The
        // exported type is what the schema takes, the array, not the text it gives.
        var ts = Emitted(Parameter(Vector(3)));

        Assert.Contains(
            "  v: z.array(z.number().min(-3.4028235677973362e+38).max(3.4028235677973362e+38)).min(3).max(3).transform((value, ctx) => sentJson(value, (message) => ctx.issues.push({ code: 'custom', message, input: value }))).pipe(z.string()).nullable(),",
            ts,
            StringComparison.Ordinal);
        Assert.Matches(@"/\*\* A vector of 3 reals: [^\n]*rounded to the nearest real[^\n]*JSON\.parse[^\n]*\*/\n  v: ", ts);
        Assert.Contains("export type PParams = z.input<typeof PParamsSchema>", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vector_output_parameter_comes_back_as_its_json_text()
    {
        var ts = Emitted(Parameter(Vector(2), output: true));

        Assert.Contains("  v: jsonText(() => z.array(z.number().min(-3.4028235677973362e+38).max(3.4028235677973362e+38)).min(2).max(2)).nullable(),\n", ts, StringComparison.Ordinal);
    }

    // ---- declared JSON --------------------------------------------------------------------------------------------

    /// <summary>The JSON a parameter of <paramref name="sql"/> is declared to hold, as the generated schema serialises it.</summary>
    private static string Serialised(string sql)
    {
        var parameter = Parameter(new IrScalar(IrScalarKind.String, null, sql)) with { Content = new IrScalar(IrScalarKind.String, null, null) };
        var match = Regex.Match(Emitted(parameter), @"\.transform\(\(value, ctx\) => (.*)\)\.pipe\(");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    [Theory]
    [InlineData("varchar(max)")]
    [InlineData("VARCHAR(60)")]
    [InlineData("char(100)")]
    public void A_char_or_varchar_parameter_s_json_is_sent_with_every_character_past_ascii_escaped(string sql) =>
        // Each UTF-16 unit of a string value, so an emoji is its two surrogates' escapes: a code page keeps an escape, and the server
        // reads it back as the character. Keys are left as written, since a path never finds an escaped key (CodePageObservationTests;
        // through the driver, MssqlFunctionTests).
        Assert.Equal(
            "escapedJson(sentJson(value, (message) => ctx.issues.push({ code: 'custom', message, input: value })))",
            Serialised(sql));

    [Theory]
    [InlineData("nvarchar(max)")]
    [InlineData("nchar(10)")]
    [InlineData("json")]
    public void An_nvarchar_or_json_parameter_s_json_is_sent_as_json_stringify_writes_it(string sql) =>
        Assert.Equal("sentJson(value, (message) => ctx.issues.push({ code: 'custom', message, input: value }))", Serialised(sql));
}
