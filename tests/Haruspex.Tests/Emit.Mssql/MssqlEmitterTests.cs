using System.Text.RegularExpressions;
using Haruspex.Diagnostics;
using Haruspex.Emit.Mssql;
using Haruspex.Emit.Mssql.Planning;
using Haruspex.Emit.TypeScript;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Mssql;

/// <summary>
/// The database module's functions on hand-built IR: what each sends, how, and what it reads. That the functions run against the
/// server is <c>MssqlFunctionTests</c>'; that they compile and lint is the emit check's.
/// </summary>
public partial class MssqlEmitterTests
{
    private static readonly IrFactSource Type = new(IrFactSourceKind.Type, "t");

    private static IrObject Procedure(string name, IrParameter[] parameters, params IrResult[] results) =>
        new("shop." + name, name, IrObjectKind.Procedure, "p.sql:1:1", [.. parameters], [.. results]);

    private static IrDocument Document(params IrObject[] objects) =>
        new(new IrSource("tsql"), [.. objects], new Dictionary<string, IrObjectType>(), []);

    private static IrParameter Parameter(string name, IrType type, bool hasDefault = false, bool output = false) => new(name, type, hasDefault, output ? new IrPassedOut() : new IrPassedIn());

    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrResult Rows = new(IrEncoding.Rowset, new IrArray(Int), []);

    private static readonly IrResult Json = new(IrEncoding.Json, Int, []);

    private static string Emitted(params IrObject[] objects) => MssqlEmitter.Emit(Document(objects)).Expected();

    [Theory]
    [InlineData("GetOrder", "getOrder")]
    [InlineData("URLParts", "urlParts")]
    [InlineData("ID", "id")]
    [InlineData("getOrder", "getOrder")]
    [InlineData("get_order", "get_order")]
    [InlineData("A", "a")]
    public void A_function_is_named_for_its_procedure_with_a_lower_case_first_word(string procedure, string function) =>
        Assert.Equal(function, FunctionPlanner.FunctionName(procedure));

    [Fact]
    public void The_parameters_are_checked_before_the_connection_is_touched()
    {
        var ts = Emitted(Procedure("GetOrder", [Parameter("@order_id", Int)], Rows));

        Assert.Matches(
            @"export async function getOrder\(db: Queryable, params: types\.GetOrderParams\): Promise<types\.GetOrder> \{\n" +
            @"  const p = await checked\(GetOrderParamsSchema, params, \(issues\) => new ParameterError\('shop\.GetOrder', issues\)\)\n" +
            @"  const request = db\.request\(\)\n  request\.stream = false\n  request\.arrayRowMode = false\n" +
            @"  request\.input\('order_id', sql\.Int, p\.order_id\)\n",
            ts);
    }

    [Fact]
    public void A_parameter_the_driver_cannot_send_by_its_name_is_refused()
    {
        // The driver keeps a request's parameters in an object keyed by name, so one named __proto__ is never sent (observed:
        // MssqlDriverObservationTests), and p.__proto__ would read the prototype.
        var refused = MssqlEmitter.Emit(Document(Procedure("GetOrder", [Parameter("@__proto__", Int)], Rows)));

        Assert.Equal(
            "p.sql:1:1: error HAR5205: shop.GetOrder has a parameter named @__proto__, which the mssql driver never sends, since it keeps a request's parameters as keys of an object; rename the parameter.",
            Assert.Single(Assert.IsType<Failed<string>>(refused).Diagnostics).ToString());
    }

    [Theory]
    [InlineData("output", "OUTPUT parameters")]
    [InlineData("returnValue", "return code")]
    public void A_set_named_for_a_key_the_function_returns_beside_its_sets_is_refused(string name, string what)
    {
        // The IR allows any identifier as a set's name; these two are this emitter's keys, which a set of either name would collide with.
        var refused = MssqlEmitter.Emit(Document(Procedure("GetOrder", [], Rows with { Name = name })));

        Assert.Equal(
            $"haruspex: error HAR5203: A result set of shop.GetOrder is named {name}, which the object its function returns already has as a key, for its {what}; rename the set.",
            Assert.Single(Assert.IsType<Failed<string>>(refused).Diagnostics).ToString());
    }

    [Fact]
    public void A_procedure_without_parameters_takes_only_the_connection() =>
        Assert.Contains("export async function listOrders(db: Queryable): Promise<", Emitted(Procedure("ListOrders", [], Rows)), StringComparison.Ordinal);

    [Fact]
    public void When_every_parameter_may_be_left_out_so_may_the_parameters_object()
    {
        var ts = Emitted(Procedure("P", [Parameter("@note", Int, hasDefault: true)], Rows), Procedure("Q", [Parameter("@note", Int, hasDefault: true), Parameter("@id", Int)], Rows));

        Assert.Contains("export async function p(db: Queryable, params: types.PParams = {}): ", ts, StringComparison.Ordinal);
        Assert.Contains("export async function q(db: Queryable, params: types.QParams): ", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_with_a_default_is_bound_only_when_given()
    {
        // Bound as undefined, the driver sends NULL, which overrides the default.
        var ts = Emitted(Procedure("P", [Parameter("@note", Int, hasDefault: true)], Rows));

        Assert.Contains("  if (p.note !== undefined) request.input('note', sql.Int, p.note)\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_whose_default_is_a_null_it_refuses_is_bound_always_and_must_be_given()
    {
        // Decision 0161: left out, it would be sent a NULL that fails the call, so it is bound as one without a default is.
        var required = Parameter("@note", Int, hasDefault: true) with { Passing = new IrPassedIn(new IrNullRefused([new("p.sql:2:1", "THROW 50001")], defaultRefused: true)) };
        var ts = Emitted(Procedure("P", [required], Rows));

        Assert.Contains("  request.input('note', sql.Int, p.note)\n", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("p.note !== undefined", ts, StringComparison.Ordinal);
        Assert.Contains("export async function p(db: Queryable, params: types.PParams): ", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_parameter_is_bound_as_output_always_without_a_default_and_when_given_with_one()
    {
        var ts = Emitted(Procedure("P", [Parameter("@total", Int, output: true), Parameter("@count", Int, hasDefault: true, output: true)], Rows));

        Assert.Contains("  request.output('total', sql.Int, p.total)\n", ts, StringComparison.Ordinal);
        Assert.Contains("  if (p.count !== undefined) request.output('count', sql.Int, p.count)\n", ts, StringComparison.Ordinal);
        Assert.Contains("  const output = await checked(POutputSchema, response.output, (issues) => new ResultError('shop.P', 'the OUTPUT parameters', issues))\n", ts, StringComparison.Ordinal);
        Assert.Contains("Promise<{ result: types.P; output: types.POutput }>", ts, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sql.NVarChar(40)", IrScalarKind.String, null, 40, IrLengthUnit.Utf16, false)]
    [InlineData("sql.NChar(3)", IrScalarKind.String, null, 3, IrLengthUnit.Utf16, true)]
    [InlineData("sql.VarChar(20)", IrScalarKind.String, null, 20, IrLengthUnit.Bytes, false)]
    [InlineData("sql.Char(8)", IrScalarKind.String, null, 8, IrLengthUnit.Bytes, true)]
    [InlineData("sql.NVarChar(sql.MAX)", IrScalarKind.String, null, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.TinyInt", IrScalarKind.Number, IrFormat.Uint8, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.SmallInt", IrScalarKind.Number, IrFormat.Int16, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.BigInt", IrScalarKind.Number, IrFormat.Int64, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.Float", IrScalarKind.Number, IrFormat.Float, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.Bit", IrScalarKind.Boolean, null, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.UniqueIdentifier", IrScalarKind.Uuid, null, 0, IrLengthUnit.Utf16, false)]
    // A date or time is sent as its ISO 8601 text, which the server converts exactly (decision 0055).
    [InlineData("sql.VarChar(sql.MAX)", IrScalarKind.Date, null, 0, IrLengthUnit.Utf16, false)]
    [InlineData("sql.VarChar(sql.MAX)", IrScalarKind.Datetime, IrFormat.Local, 0, IrLengthUnit.Utf16, false)]
    // A binary value is sent as VarBinary of its length, which the server pads to a fixed one: the driver's types give Binary no length.
    [InlineData("sql.VarBinary(16)", IrScalarKind.Bytes, null, 16, IrLengthUnit.Bytes, false)]
    [InlineData("sql.VarBinary(32)", IrScalarKind.Bytes, null, 32, IrLengthUnit.Bytes, true)]
    [InlineData("sql.VarBinary(sql.MAX)", IrScalarKind.Bytes, null, 0, IrLengthUnit.Bytes, false)]
    // XML is sent as the driver's Xml, text the server parses (decision 0133).
    [InlineData("sql.Xml", IrScalarKind.Xml, null, 0, IrLengthUnit.Utf16, false)]
    public void Each_parameter_is_sent_with_the_driver_s_type_for_its_declared_one(string driver, IrScalarKind kind, IrFormat? format, int length, IrLengthUnit unit, bool isFixed)
    {
        var facets = length > 0 ? new IrFacets(Length: new IrLength(length, isFixed, unit, IrByteEncoding.Unknown, Type)) : null;
        var ts = Emitted(Procedure("P", [Parameter("@v", new IrScalar(kind, format, "t", facets))], Rows));

        Assert.Contains($"  request.input('v', {driver}, p.v)\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_with_an_xml_output_parameter_has_no_function_and_the_rest_of_the_module_is_written()
    {
        // An_xml_output_parameter_fails_the_call_whatever_it_is_bound_as (mssql 12.7.14): error 257 however it is bound. The warning
        // leaves out that one function; a procedure that only takes xml, beside it, has its function.
        var xml = new IrScalar(IrScalarKind.Xml, null, "xml");
        var emitted = MssqlEmitter.Emit(Document(Procedure("Describe", [Parameter("@spec", xml, output: true)], Rows), Procedure("Take", [Parameter("@spec", xml)], Rows)));

        var module = Assert.IsType<Succeeded<string>>(emitted);
        var warning = Assert.Single(module.Diagnostics);
        Assert.Equal(("HAR5206", DiagnosticSeverity.Warning), (warning.Code.ToString(), warning.Severity));
        Assert.Contains("shop.Describe has an xml OUTPUT parameter, @spec", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("function describe(", module.Value, StringComparison.Ordinal);
        Assert.Contains("function take(", module.Value, StringComparison.Ordinal);
        Assert.Contains("request.input('spec', sql.Xml, p.spec)", module.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_with_a_json_output_parameter_with_no_default_has_no_function()
    {
        // A_json_output_parameter_fails_the_call_whatever_it_is_bound_as (mssql 12.7.14). One that only takes json keeps its function, as does
        // one whose JSON text is a vector's or whose string holds JSON. An IR may also say json of a scalar.
        var json = new IrJsonText();
        var vector = new IrJsonText(new IrArray(new IrScalar(IrScalarKind.Number, IrFormat.Float, "real")) { MinItems = 3, MaxItems = 3 });
        var emitted = MssqlEmitter.Emit(Document(
            Procedure("Describe", [Parameter("@spec", json, output: true)], Rows),
            Procedure("Report", [Parameter("@spec", new IrScalar(IrScalarKind.String, null, "json"), output: true)], Rows),
            Procedure("Take", [Parameter("@spec", json)], Rows),
            Procedure("Embed", [Parameter("@spec", vector, output: true)], Rows),
            Procedure("Say", [Parameter("@spec", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), output: true)], Rows)));

        var module = Assert.IsType<Succeeded<string>>(emitted);
        const string Reason = "which the mssql driver (12.7.14) can't receive: the call fails with error 257 however it is bound, so the module has no function for it. Return the JSON in a result set instead, or convert it to nvarchar(max) in the procedure.";
        Assert.Equal([$"shop.Describe has a json OUTPUT parameter, @spec, {Reason}", $"shop.Report has a json OUTPUT parameter, @spec, {Reason}"], module.Diagnostics.Select(d => d.Message));
        Assert.Equal(["embed", "say", "take"], Functions().Matches(module.Value).Select(m => m.Groups["name"].Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_procedure_with_an_output_parameter_of_no_known_type_and_no_default_has_no_function_and_the_warning_says_which_and_why()
    {
        // Bound without a driver's type, the function doesn't compile, and nor does the module. One that only takes such a value is bound for
        // the driver to type. Where another such parameter has a default, the one that costs the function is the one named.
        var unknown = new IrUnknownType(IrUnknownReason.UnsupportedSqlType);
        var document = Document(
            Procedure("Pick", [Parameter("@n", Int, output: true), Parameter("@spare", unknown, hasDefault: true, output: true), Parameter("@any", unknown, output: true)], Rows),
            Procedure("Take", [Parameter("@any", unknown)], Rows),
            Procedure("Count", [Parameter("@n", Int, output: true)], Rows));
        var emitted = MssqlEmitter.Emit(document with { Unknowns = [new IrUnknown("shop.Pick", "parameters.@any", IrUnknownReason.UnsupportedSqlType, "The type sql_variant is not modelled yet.", "p.sql:1:1")] });

        var module = Assert.IsType<Succeeded<string>>(emitted);
        Assert.Equal(["count", "take"], Functions().Matches(module.Value).Select(m => m.Groups["name"].Value).Order(StringComparer.Ordinal));
        var warning = Assert.Single(module.Diagnostics);
        Assert.Equal("shop.Pick has an OUTPUT parameter, @any, that no type of the mssql driver can be chosen for (The type sql_variant is not modelled yet), so the module has no function for it. Return the value in a result set instead, or give the parameter a type haruspex knows.", warning.Message);
        Assert.Equal(("HAR5206", DiagnosticSeverity.Warning), (warning.Code.ToString(), warning.Severity));
    }

    /// <summary>Another type wouldn't be known either while a script changes the procedure, so the advice is to put the change in its CREATE.</summary>
    [Theory]
    [InlineData(false, ", so the module has no function for it. Write the change into the procedure's CREATE.")]
    [InlineData(true, ". It has a default, so the function leaves it out: it takes no value for it, the default applies, and what the procedure sets it to doesn't come back. If you need the value, write the change into the procedure's CREATE.")]
    public void An_output_parameter_of_a_changed_procedure_is_put_down_to_the_change(bool hasDefault, string said)
    {
        var emitted = MssqlEmitter.Emit(Document(
            Procedure("Pick", [Parameter("@any", new IrUnknownType(IrUnknownReason.Redefined), hasDefault: hasDefault, output: true)], Rows),
            Procedure("Count", [Parameter("@n", Int, output: true)], Rows)));

        var warning = Assert.Single(Assert.IsType<Succeeded<string>>(emitted).Diagnostics);
        Assert.Equal("shop.Pick has an OUTPUT parameter, @any, that no type of the mssql driver can be chosen for" + said, warning.Message);
    }

    private const string LeavesOut = "It has a default, so the function leaves it out: it takes no value for it, the default applies, and what the procedure sets it to doesn't come back. If you need the value, return";

    [Fact]
    public void An_output_parameter_that_can_t_be_received_is_left_out_of_the_function_where_it_has_a_default()
    {
        // Every_type_the_driver_can_t_receive_may_be_left_out_where_it_has_a_default (OutputParameterTests): the procedure runs without it, and
        // the rest of what it hands back arrives.
        var emitted = MssqlEmitter.Emit(Document(
            Procedure("Describe", [Parameter("@id", Int), Parameter("@spec", new IrScalar(IrScalarKind.Xml, null, "xml"), hasDefault: true, output: true), Parameter("@n", Int, output: true), Parameter("@odd name", new IrJsonText(), hasDefault: true, output: true)], Rows)));

        var module = Assert.IsType<Succeeded<string>>(emitted);
        const string Message = "Must be left out: no type of the mssql driver is known to receive this OUTPUT parameter, so no value is sent for it";
        Assert.EndsWith(
            $$"""
            /**
             * Calls shop.Describe.
             * Takes no spec, an OUTPUT parameter no type of the mssql driver is known to receive: its default applies, and what the procedure sets it to doesn't come back.
             * Takes no odd name, an OUTPUT parameter no type of the mssql driver is known to receive: its default applies, and what the procedure sets it to doesn't come back.
             * A DescribeParams, as its schema's parse returns, may hold them, so TypeScript refuses one here: pass its other properties.
             */
            export async function describe(db: Queryable, params: types.DescribeParams & { spec?: never; 'odd name'?: never }): Promise<{ result: types.Describe; output: Omit<types.DescribeOutput, 'spec' | 'odd name'> }> {
              const p = await checked(DescribeParamsSchema, params, (issues) => new ParameterError('shop.Describe', issues))
              if (p.spec !== undefined) throw new ParameterError('shop.Describe', [{ message: '{{Message}}', path: ['spec'] }])
              if (p['odd name'] !== undefined) throw new ParameterError('shop.Describe', [{ message: '{{Message}}', path: ['odd name'] }])
              const request = db.request()
              request.stream = false
              request.arrayRowMode = false
              request.input('id', sql.Int, p.id)
              request.output('n', sql.Int, p.n)
              const response = await request.execute('[shop].[Describe]')

            """,
            module.Value[..module.Value.IndexOf("  const sets", StringComparison.Ordinal)],
            StringComparison.Ordinal);
        Assert.Equal(
            [
                $"shop.Describe has an xml OUTPUT parameter, @spec, which the mssql driver (12.7.14) can't receive: a call that gives it fails with error 257 however it is bound. {LeavesOut} the XML in a result set instead, or convert it to nvarchar(max) in the procedure.",
                $"shop.Describe has a json OUTPUT parameter, @odd name, which the mssql driver (12.7.14) can't receive: a call that gives it fails with error 257 however it is bound. {LeavesOut} the JSON in a result set instead, or convert it to nvarchar(max) in the procedure.",
            ],
            module.Diagnostics.Select(d => d.Message));
        Assert.All(module.Diagnostics, d => Assert.Equal(("HAR5206", DiagnosticSeverity.Warning), (d.Code.ToString(), d.Severity)));
    }

    [Fact]
    public void A_function_whose_only_output_parameter_is_left_out_returns_its_result_itself_and_still_takes_the_parameters_to_refuse_it()
    {
        var emitted = MssqlEmitter.Emit(Document(Procedure("Spare", [Parameter("@any", new IrUnknownType(IrUnknownReason.UnsupportedSqlType), hasDefault: true, output: true)], Rows)));

        var module = Assert.IsType<Succeeded<string>>(emitted);
        Assert.Contains("export async function spare(db: Queryable, params: types.SpareParams & { any?: never } = {}): Promise<types.Spare> {\n", module.Value, StringComparison.Ordinal);
        Assert.Contains("import {\n  SpareParamsSchema,\n  SpareSchema,\n}", module.Value, StringComparison.Ordinal);
        Assert.Contains("  if (p.any !== undefined) throw new ParameterError('shop.Spare', ", module.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("request.output(", module.Value, StringComparison.Ordinal);
        Assert.Equal($"shop.Spare has an OUTPUT parameter, @any, that no type of the mssql driver can be chosen for. {LeavesOut} the value in a result set instead, or give the parameter a type haruspex knows.", Assert.Single(module.Diagnostics).Message);
    }

    [GeneratedRegex(@"^export async function (?<name>\w+)\(", RegexOptions.Multiline)]
    private static partial Regex Functions();

    private static IrScalar Decimal(int precision, int scale) =>
        new(IrScalarKind.Number, IrFormat.Decimal, $"decimal({precision},{scale})", new IrFacets(Digits: new IrDigits(precision, scale, Type)));

    /// <summary>A <c>money</c>, which its range tells from a <c>decimal(19,4)</c>.</summary>
    private static readonly IrScalar Money = new(
        IrScalarKind.Number, IrFormat.Decimal, "money", new IrFacets(Min: new("-922337203685477.5808", true, Type), Max: new("922337203685477.5807", true, Type), Digits: new IrDigits(19, 4, Type)));

    [Theory]
    [InlineData(5, 2)]
    [InlineData(10, 4)]
    [InlineData(15, 0)]
    [InlineData(15, 15)]
    public void A_decimal_of_at_most_15_digits_is_sent_with_its_precision_and_scale(int precision, int scale)
    {
        var ts = Emitted(Procedure("P", [Parameter("@v", Decimal(precision, scale)), Parameter("@o", Decimal(precision, scale), output: true)], Rows));

        Assert.Contains($"  request.input('v', sql.Decimal({precision}, {scale}), p.v)\n  request.output('o', sql.Decimal({precision}, {scale}), p.o)\n", ts, StringComparison.Ordinal);
        Assert.Contains("checked(POutputSchema, response.output, ", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("decimalText", ts, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(16, 0)]
    [InlineData(16, 16)]
    [InlineData(19, 4)]
    [InlineData(38, 30)]
    public void A_decimal_of_more_digits_is_sent_as_its_text_and_read_back_from_it(int precision, int scale)
    {
        // The driver would write it as a double's whole number of its last place, which past 2^51 may be another (decision 0204).
        var ts = Emitted(Procedure("P", [Parameter("@v", Decimal(precision, scale)), Parameter("@o", Decimal(precision, scale), output: true)], Rows));

        Assert.Contains("  request.input('v', sql.VarChar(41), decimalText(p.v))\n  request.output('o', sql.VarChar(41), decimalText(p.o))\n", ts, StringComparison.Ordinal);
        Assert.Contains("checked(POutputSchema, { ...response.output, o: fromDecimalText(response.output.o) }, ", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("moneyBytes", ts, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Money_is_sent_as_its_text_and_an_output_one_as_its_bytes_both_ways()
    {
        var ts = Emitted(Procedure("P", [Parameter("@v", Money), Parameter("@o", Money, output: true)], Rows));

        Assert.Contains("  request.input('v', sql.VarChar(41), decimalText(p.v))\n  request.output('o', sql.VarBinary(8), moneyBytes(p.o))\n", ts, StringComparison.Ordinal);
        Assert.Contains("checked(POutputSchema, { ...response.output, o: fromMoneyBytes(response.output.o) }, ", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("fromDecimalText", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_decimal_the_call_may_leave_out_is_read_only_when_it_comes_back()
    {
        // Read always, one left out would become a key whose value is undefined. A name that isn't an identifier is quoted.
        var ts = Emitted(Procedure("P", [Parameter("@o", Decimal(38, 30), hasDefault: true, output: true), Parameter("@a b", Money, output: true)], Rows));

        Assert.Contains("  if (p.o !== undefined) request.output('o', sql.VarChar(41), decimalText(p.o))\n  request.output('a b', sql.VarBinary(8), moneyBytes(p['a b']))\n", ts, StringComparison.Ordinal);
        Assert.Contains("{ ...response.output, ...('o' in response.output ? { o: fromDecimalText(response.output.o) } : {}), 'a b': fromMoneyBytes(response.output['a b']) }", ts, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sql.Date", IrScalarKind.Date, null, "date")]
    [InlineData("sql.Time(0)", IrScalarKind.Time, null, "time(0)")]
    [InlineData("sql.Time(7)", IrScalarKind.Time, null, "time(7)")]
    [InlineData("sql.DateTime", IrScalarKind.Datetime, IrFormat.Local, "datetime")]
    // As DateTime: the driver's SmallDateTime miscounts the days in some zones (MssqlDriverObservationTests).
    [InlineData("sql.DateTime", IrScalarKind.Datetime, IrFormat.Local, "smalldatetime")]
    [InlineData("sql.DateTime2(0)", IrScalarKind.Datetime, IrFormat.Local, "datetime2(0)")]
    [InlineData("sql.DateTime2(7)", IrScalarKind.Datetime, IrFormat.Local, "datetime2(7)")]
    [InlineData("sql.DateTimeOffset(3)", IrScalarKind.Datetime, IrFormat.Offset, "datetimeoffset(3)")]
    // A type not spelt as decision 0041 spells it, from IR written by hand: the widest of its kind.
    [InlineData("sql.Date", IrScalarKind.Date, null, "t")]
    [InlineData("sql.Time(7)", IrScalarKind.Time, null, "t")]
    [InlineData("sql.DateTime2(7)", IrScalarKind.Datetime, IrFormat.Local, "t")]
    [InlineData("sql.DateTimeOffset(7)", IrScalarKind.Datetime, IrFormat.Offset, "t")]
    public void An_output_date_or_time_is_bound_as_its_own_type_both_ways_and_an_input_one_as_its_text(string driver, IrScalarKind kind, IrFormat? format, string sql)
    {
        var type = new IrScalar(kind, format, sql);
        var ts = Emitted(Procedure("P", [Parameter("@v", type), Parameter("@o", type, output: true), Parameter("@d", type, hasDefault: true, output: true)], Rows));

        Assert.Contains($"  request.input('v', sql.VarChar(sql.MAX), p.v)\n  request.output('o', {driver}, clockTime(p.o))\n  if (p.d !== undefined) request.output('d', {driver}, clockTime(p.d))\n", ts, StringComparison.Ordinal);

        // What comes back is the Date a column gives, which the schema reads as it is.
        Assert.Contains("checked(POutputSchema, response.output, ", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("clockTime(", Emitted(Procedure("P", [Parameter("@v", type)], Rows)), StringComparison.Ordinal);
    }

    private static readonly string[] DecimalHelpers = ["decimalText", "moneyBytes", "fromDecimalText", "fromMoneyBytes"];

    [Fact]
    public void Each_decimal_helper_is_written_only_where_a_function_uses_it()
    {
        static string Helpers(params IrParameter[] parameters)
        {
            var ts = Emitted(Procedure("P", parameters, Rows));
            return string.Join(", ", DecimalHelpers.Where(n => ts.Contains($"function {n}(", StringComparison.Ordinal)));
        }

        Assert.Equal("", Helpers(Parameter("@v", Decimal(15, 2))));
        Assert.Equal("decimalText", Helpers(Parameter("@v", Money)));
        Assert.Equal("decimalText, fromDecimalText", Helpers(Parameter("@v", Decimal(38, 30), output: true)));
        Assert.Equal("decimalText, moneyBytes, fromMoneyBytes", Helpers(Parameter("@v", Money, output: true)));
    }

    [Fact]
    public void A_parameter_whose_type_is_not_known_is_sent_for_the_driver_to_type() =>
        Assert.Contains(
            "  if (p.lines !== undefined) request.input('lines', p.lines)\n",
            Emitted(Procedure("P", [Parameter("@lines", new IrUnknownType(IrUnknownReason.UnsupportedSqlType), hasDefault: true)], Rows)),
            StringComparison.Ordinal);

    [Fact]
    public void Each_result_set_is_read_by_its_encoding_and_several_are_named_in_order()
    {
        var ts = Emitted(Procedure("P", [], Rows, Json));

        Assert.Contains("Promise<{ result1: types.P[0]; result2: types.P[1] }>", ts, StringComparison.Ordinal);
        Assert.Contains("  const [result1, result2] = await checked(PSchema, [readRows(sets[0]), readJson(sets[1], (message) => new ResultError('shop.P', 'the results', [{ message, path: [1] }], true))], ", ts, StringComparison.Ordinal);
        Assert.Contains("  return { result1, result2 }\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void One_result_set_with_no_output_and_no_return_code_is_returned_itself()
    {
        var ts = Emitted(Procedure("P", [], Rows));

        Assert.Contains("export async function p(db: Queryable): Promise<types.P> {\n", ts, StringComparison.Ordinal);
        Assert.Contains("  return result\n}\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_return_code_other_than_0_comes_back_named_beside_the_result()
    {
        var ts = Emitted(Procedure("P", [], Rows) with { ReturnsCode = true }, Procedure("Q", []) with { ReturnsCode = true });

        Assert.Contains("export async function p(db: Queryable): Promise<{ result: types.P; returnValue: number }> {\n", ts, StringComparison.Ordinal);
        Assert.Contains("  return { result, returnValue: response.returnValue as number }\n", ts, StringComparison.Ordinal);
        Assert.Contains("export async function q(db: Queryable): Promise<{ returnValue: number }> {\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_of_no_result_sets_no_output_and_no_return_code_returns_nothing()
    {
        var ts = Emitted(Procedure("P", []));

        Assert.Contains(
            "export async function p(db: Queryable): Promise<void> {\n  const request = db.request()\n  request.stream = false\n  request.arrayRowMode = false\n  await request.execute('[shop].[P]')\n}\n",
            ts,
            StringComparison.Ordinal);
        Assert.DoesNotContain("PSchema", ts, StringComparison.Ordinal);
    }

    private static readonly IrResult NotRun = new(IrEncoding.Rowset, new IrArray(Int), []) { MissingBecause = [new IrNullReason(IrNullRule.NotRun, "p.sql:2:1")] };

    private static string Strict(params IrObject[] objects) => MssqlEmitter.Emit(Document(objects), new MssqlOptions { RefusesExtraResultSets = true }).Expected();

    [Fact]
    public void Fewer_result_sets_than_every_call_returns_fail_and_more_are_ignored_by_default()
    {
        // Two sets every call returns, then one that may not run: fewer than two is a database out of step; a third, or a
        // fourth the function doesn't know, is read past (decision 0063).
        var ts = Emitted(Procedure("P", [], Rows, Rows, NotRun));

        Assert.Contains(
            "  if (sets.length < 2) throw new ResultError('shop.P', 'the results', [{ message: `Expected at least 2 result sets, received ${String(sets.length)}` }])\n",
            ts,
            StringComparison.Ordinal);
        Assert.DoesNotContain("sets.length >", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_for_json_set_absent_only_when_no_rows_match_still_counts_as_arriving()
    {
        // FOR JSON over no rows still sends its set, one row of empty text (observed); only a statement that doesn't run leaves
        // a set out. So both sets below always arrive.
        var noRows = new IrResult(IrEncoding.Json, Int, [new IrNullReason(IrNullRule.NoRows, "p.sql:2:1")]);

        Assert.Contains("  if (sets.length < 2) throw ", Emitted(Procedure("P", [], noRows, Rows)), StringComparison.Ordinal);
        Assert.Contains("  if (sets.length !== 2) throw ", Strict(Procedure("P", [], noRows, Rows)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_whose_sets_may_all_be_missing_checks_no_count_by_default()
    {
        Assert.DoesNotContain("sets.length", Emitted(Procedure("P", [], NotRun)), StringComparison.Ordinal);
        Assert.DoesNotContain("sets.length", Emitted(Procedure("P", [])), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rows, rows", "sets.length !== 2", "Expected exactly 2 result sets")]
    [InlineData("rows, not run", "sets.length < 1 || sets.length > 2", "Expected between 1 and 2 result sets")]
    [InlineData("not run", "sets.length > 1", "Expected at most one result set")]
    [InlineData("rows", "sets.length !== 1", "Expected exactly one result set")]
    [InlineData("", "sets.length > 0", "Expected no result sets")]
    public void Under_strict_objects_a_result_set_the_function_does_not_know_fails(string results, string condition, string expected)
    {
        IrResult[] sets = [.. results.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(r => r == "rows" ? Rows : NotRun)];

        var ts = Strict(Procedure("P", [], sets));

        Assert.Contains(
            $"  if ({condition}) throw new ResultError('shop.P', 'the results', [{{ message: `{expected}, received ${{String(sets.length)}}` }}])\n",
            ts,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Under_strict_objects_a_procedure_of_no_result_sets_still_reads_the_response()
    {
        Assert.Contains(
            "  const response = await request.execute('[shop].[P]')\n  const sets = response.recordsets as unknown as readonly unknown[]\n  if (sets.length > 0) ",
            Strict(Procedure("P", [])),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Results_that_cannot_be_listed_are_handed_over_as_they_arrive_through_their_schema()
    {
        var unknown = new IrObject("shop.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], null);

        Assert.Contains("  const result = await checked(PSchema, sets, ", Emitted(unknown), StringComparison.Ordinal);
    }

    [Fact]
    public void A_helper_is_written_only_where_a_function_uses_it()
    {
        // A linter reports a function nothing calls.
        var ts = Emitted(Procedure("P", []));

        Assert.DoesNotContain("function readRows", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("function readJson", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("function checked", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void The_database_s_own_error_is_not_caught()
    {
        var ts = Emitted(Procedure("P", [Parameter("@v", Int)], Rows, Json));

        Assert.DoesNotContain("catch", ts[ts.IndexOf("export async function p", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void A_json_result_that_is_not_json_fails_as_its_schema_would_with_the_set_s_name_where_it_has_one()
    {
        Assert.Contains("readJson(sets[0], (message) => new ResultError('shop.P', 'the results', [{ message }])), ", Emitted(Procedure("P", [], Json)), StringComparison.Ordinal);
        Assert.Contains(
            "lines: readJson(sets[1], (message) => new ResultError('shop.P', 'the results', [{ message, path: ['lines'] }])) }, ",
            Emitted(Procedure("P", [], Rows with { Name = "order" }, Json with { Name = "lines" })),
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_module_imports_its_schemas_by_name_and_its_types_through_a_namespace()
    {
        var ts = MssqlEmitter.Emit(
            Document(Procedure("B", [Parameter("@v", Int)], Rows), Procedure("A", [], Rows)),
            new MssqlOptions { SchemaModule = "./db.zod" }).Expected();

        Assert.Contains("import type * as types from './db.zod'\nimport {\n  ASchema,\n  BParamsSchema,\n  BSchema,\n} from './db.zod'\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void The_schemas_are_imported_by_the_file_they_compile_to_by_default() =>

        // An ECMAScript module needs the .js, which TypeScript maps to the .ts under every module resolution.
        Assert.Contains("} from './haruspex.zod.js'\n", Emitted(Procedure("P", [], Rows)), StringComparison.Ordinal);

    [Fact]
    public void Server_only_is_imported_first_when_asked_and_never_otherwise()
    {
        var document = Document(Procedure("P", [], Rows));

        Assert.Contains("\nimport 'server-only'\nimport sql from 'mssql'\n", MssqlEmitter.Emit(document, new MssqlOptions { ServerOnly = true }).Expected(), StringComparison.Ordinal);
        Assert.DoesNotContain("server-only", MssqlEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Delete", "reserved")]
    [InlineData("Sql", "uses for itself")]
    [InlineData("readJson", "uses for itself")]
    public void A_function_name_that_is_reserved_or_the_module_s_own_is_refused(string procedure, string why)
    {
        var refusal = Assert.Single(MssqlEmitter.Emit(Document(Procedure(procedure, [], Rows)), new MssqlOptions { IsReserved = TypeScriptNames.IsReserved }).Diagnostics);

        Assert.Equal(MssqlCodes.FunctionNameTaken, refusal.Code);
        Assert.Contains(why, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A function can't take the name of a schema the module imports, and it imports the schema of another's <c>OUTPUT</c> parameters only where it
    /// reads one back. An <c>xml</c> one with a default is left out of its function, so nothing is read and the name is free.
    /// </summary>
    [Fact]
    public void A_function_may_be_named_as_the_schema_of_output_parameters_that_are_all_left_out()
    {
        var other = Procedure("getOutputSchema", [], Rows);
        var xml = Parameter("@doc", new IrScalar(IrScalarKind.Xml, null, "xml"), hasDefault: true, output: true);

        var planned = MssqlEmitter.Emit(Document(Procedure("get", [xml], Rows), other));
        Assert.Equal([MssqlCodes.OutputCannotBeReceived], planned.Diagnostics.Select(d => d.Code));
        Assert.Contains("export async function getOutputSchema(db: Queryable)", planned.Expected(), StringComparison.Ordinal);

        // With one that is read back beside it, the schema is imported and the name is taken.
        var refused = MssqlEmitter.Emit(Document(Procedure("get", [xml, Parameter("@total", Int, output: true)], Rows), other));
        Assert.Contains(refused.Diagnostics, d => d.Code == MssqlCodes.FunctionNameTaken && d.Message.Contains("getOutputSchema, which is a name the module imports", StringComparison.Ordinal));
    }

    [Fact]
    public void A_function_named_as_its_own_results_type_is_not_refused() =>

        // Camel-case naming names the type getOrder too; the types come through their namespace.
        Assert.Contains("export async function getOrder(db: Queryable): Promise<types.getOrder> {", Emitted(Procedure("getOrder", [], Rows)), StringComparison.Ordinal);

    [Fact]
    public void Two_procedures_whose_functions_would_share_a_name_are_refused()
    {
        var refusal = Assert.Single(MssqlEmitter.Emit(Document(Procedure("GetX", [], Rows), Procedure("getX", [], Rows))).Diagnostics);

        Assert.Contains("the function of shop.GetX too", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_name_the_module_binds_for_itself_is_one_the_planner_keeps_from_functions()
    {
        // A procedure that needs every helper, a table-valued parameter's among them, whose function is left out of the names
        // declared; sql and types are imported.
        var ts = MssqlEmitter.Emit(WithTableValued(Document(Procedure("P", [Parameter("@v", Int), Parameter("@rate", Decimal(38, 30), output: true), Parameter("@total", Money, output: true), Parameter("@due", new IrScalar(IrScalarKind.Date, null, "date"), output: true)], Rows, Json)))).Expected();
        var declared = Declarations().Matches(ts).Select(m => m.Groups["name"].Value).Where(n => n is not "p" and not "addLines").Append("sql").Append("types").Order(StringComparer.Ordinal);

        Assert.Equal(FunctionPlanner.ModuleNames.Order(StringComparer.Ordinal), declared);
    }

    [Fact]
    public void Every_name_the_functions_import_is_one_the_zod_module_exports()
    {
        // The two emitters meet only in the generated files (SchemaModuleNames); this holds the names together.
        var document = Document(
            Procedure("GetOrder", [Parameter("@order_id", Int), Parameter("@total", Int, output: true)], Rows),
            Procedure("ListOrders", [], Rows, Json));
        var functions = MssqlEmitter.Emit(document).Expected();
        var schemas = ZodEmitter.Emit(document).Expected();

        var imported = Imported().Match(functions).Groups["names"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Concat(TypesUsed().Matches(functions).Select(m => m.Groups["name"].Value))
            .ToList();
        Assert.NotEmpty(imported);
        Assert.All(imported, name => Assert.Matches($@"\nexport (const|type) {name} = ", schemas));
    }

    [GeneratedRegex(@"^(?:export )?(?:interface|class|async function|function|const) (?<name>\w+)", RegexOptions.Multiline)]
    private static partial Regex Declarations();

    [GeneratedRegex(@"\nimport \{(?<names>[^}]*)\} from")]
    private static partial Regex Imported();

    [GeneratedRegex(@"\btypes\.(?<name>\w+)")]
    private static partial Regex TypesUsed();
}
