using System.Text.RegularExpressions;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Emit.Mssql;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Mssql;

/// <summary>A table-valued parameter's binding: an <c>sql.Table</c> of its type, every column declared, in the type's order.</summary>
public partial class MssqlEmitterTests
{
    private static readonly IrScalar Remark = new(IrScalarKind.String, null, "nvarchar(20)", new IrFacets(Length: new IrLength(20, false, IrLengthUnit.Utf16, IrByteEncoding.Unknown, Type)));

    private static readonly IrScalar Day = new(IrScalarKind.Date, null, "date");

    /// <summary>The document with a procedure <c>shop.AddLines</c> taking <c>@lines</c> of <c>[shop].[line list]</c>, whose columns are as given.</summary>
    private static IrDocument WithTableValued(IrDocument document, params (string Name, IrType Type)[] columns)
    {
        if (columns.Length == 0)
            columns = [("first col", Int), ("select", Remark), ("day", Day)];
        var row = new IrObjectType([.. columns.Select(c => new IrField(c.Name, c.Type, IrPresence.Always, []))])
        {
            Identity = new IrTypeIdentity(IrTypeOwner.TableType, "shop.line list", "<shop.line list>"),
        };
        var definition = new IrTableType("shop", "line list", [.. columns.Select(c => new IrTableColumn(c.Name, (c.Type as IrScalar)?.Sql ?? "json", false) { Type = c.Type })], "t.sql:1:1");
        var addLines = Procedure("AddLines", [new IrParameter("@lines", new IrArray(new IrRef("LineListRow")), HasDefault: true, Passing: new IrPassedTable("shop.line list"))], Rows);
        return document with
        {
            Objects = [.. document.Objects, addLines],
            Types = new Dictionary<string, IrObjectType>(document.Types) { ["LineListRow"] = row },
            TableTypes = new Dictionary<string, IrTableType> { ["shop.line list"] = definition }.ToEquatableMap(t => t.Key, t => t.Value),
        };
    }

    [Fact]
    public void A_table_valued_parameter_is_sent_as_a_table_of_its_type_by_schema_and_name_every_column_in_the_type_s_order()
    {
        var ts = MssqlEmitter.Emit(WithTableValued(Document())).Expected();

        // Named apart, so a name with a space or a dot needs no quoting; a date as text, as a scalar parameter is sent.
        Assert.Contains(
            "  if (p.lines !== undefined) request.input('lines', table('shop', 'line list', [['first col', sql.Int], ['select', sql.NVarChar(20)], ['day', sql.VarChar(sql.MAX)]], p.lines))\n",
            ts,
            StringComparison.Ordinal);
        Assert.Contains("function table(", ts, StringComparison.Ordinal);
        Assert.Contains("function cell(", ts, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("date", IrScalarKind.Date, null)]
    [InlineData("time(3)", IrScalarKind.Time, null)]
    [InlineData("datetime2(0)", IrScalarKind.Datetime, IrFormat.Local)]
    [InlineData("datetime", IrScalarKind.Datetime, IrFormat.Local)]
    [InlineData("smalldatetime", IrScalarKind.Datetime, IrFormat.Local)]
    [InlineData("datetimeoffset(7)", IrScalarKind.Datetime, IrFormat.Offset)]
    public void A_table_type_s_date_or_time_column_is_declared_to_the_driver_as_text(string sql, IrScalarKind kind, IrFormat? format)
    {
        // As the driver's own date types, a value would be read in the process's time zone (decision 0055).
        var ts = MssqlEmitter.Emit(WithTableValued(Document(), ("at", new IrScalar(kind, format, sql)))).Expected();

        Assert.Contains("[['at', sql.VarChar(sql.MAX)]]", ts, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("varchar(10)", 10, false, IrLengthUnit.Bytes, "sql.NVarChar(10)")]
    [InlineData("char(3)", 3, true, IrLengthUnit.Bytes, "sql.NVarChar(3)")]
    [InlineData("varchar(4000)", 4000, false, IrLengthUnit.Bytes, "sql.NVarChar(4000)")]
    [InlineData("varchar(4001)", 4001, false, IrLengthUnit.Bytes, "sql.NVarChar(sql.MAX)")]
    [InlineData("char(8000)", 8000, true, IrLengthUnit.Bytes, "sql.NVarChar(sql.MAX)")]
    [InlineData("nvarchar(10)", 10, false, IrLengthUnit.Utf16, "sql.NVarChar(10)")]
    [InlineData("nchar(3)", 3, true, IrLengthUnit.Utf16, "sql.NChar(3)")]
    public void A_table_type_s_text_column_is_sent_as_nvarchar_so_that_only_its_own_code_page_can_lose_a_character(string sql, int length, bool isFixed, IrLengthUnit unit, string sent)
    {
        // Why: docs/decisions/0303-a-table-row-s-text-is-sent-as-nvarchar.md.
        var text = new IrScalar(IrScalarKind.String, null, sql, new IrFacets(Length: new IrLength(length, isFixed, unit, IrByteEncoding.Unknown, Type)));
        var ts = MssqlEmitter.Emit(WithTableValued(Document(Procedure("P", [Parameter("@v", text)], Rows)), ("at", text))).Expected();

        Assert.Contains($"[['at', {sent}]]", ts, StringComparison.Ordinal);

        // A parameter of its own is sent as its declared type.
        var (name, size) = (sql.Split('(')[0], sql.Split('(', ')')[1]);
        Assert.Contains($"request.input('v', sql.{name switch { "varchar" => "VarChar", "char" => "Char", "nchar" => "NChar", _ => "NVarChar" }}({size}), ", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wide_decimal_or_money_column_is_declared_as_text_and_names_the_helper_its_numbers_go_through()
    {
        var ts = MssqlEmitter.Emit(WithTableValued(Document(), ("id", Int), ("rate", Decimal(38, 30)), ("price", Money), ("part", Decimal(9, 2)))).Expected();

        Assert.Contains(
            "[['id', sql.Int], ['rate', sql.VarChar(41), decimalText], ['price', sql.VarChar(41), decimalText], ['part', sql.Decimal(9, 2)]]",
            ts,
            StringComparison.Ordinal);
        Assert.Contains("  columns: readonly (readonly [string, sql.ISqlType | (() => sql.ISqlType), ((value: number) => string | null)?])[],\n", ts, StringComparison.Ordinal);
        Assert.Contains("        return convert && typeof given === 'number' ? convert(given) : cell(given)\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_of_no_wide_decimal_is_built_as_it_was_whatever_else_the_module_sends()
    {
        // The helper changes only for a module that has a column to convert.
        static string Table(IrDocument document) => TableHelper().Match(MssqlEmitter.Emit(document).Expected()).Value;

        var plain = Table(WithTableValued(Document()));
        Assert.Contains("for (const row of rows) value.rows.add(...columns.map(([column]) => cell(row[column])))\n", plain, StringComparison.Ordinal);
        Assert.Equal(plain, Table(WithTableValued(Document(Procedure("P", [Parameter("@v", Money)], Rows)))));
    }

    [GeneratedRegex(@"\nfunction table\(.*?\n\}\n", RegexOptions.Singleline)]
    private static partial Regex TableHelper();

    [Fact]
    public void A_json_or_vector_column_is_declared_to_the_driver_as_a_json_or_vector_parameter_is()
    {
        // Observed: a json or vector column takes its text as nvarchar(max). The function binds what the schema gives, the text, as
        // a vector parameter's is. Why: docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
        var vector = new IrJsonText(new IrArray(new IrScalar(IrScalarKind.Number, IrFormat.Float, "real")) { MinItems = 3, MaxItems = 3 });
        var ts = MssqlEmitter.Emit(WithTableValued(Document(), ("j", new IrJsonText()), ("v", vector))).Expected();

        Assert.Contains("[['j', sql.NVarChar(sql.MAX)], ['v', sql.NVarChar(sql.MAX)]]", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_that_sends_no_table_has_no_helper_to_build_one() =>

        // A linter reports a function nothing calls.
        Assert.DoesNotContain("function table(", Emitted(Procedure("P", [Parameter("@v", Int)], Rows)), StringComparison.Ordinal);

    [Fact]
    public void A_table_type_s_column_the_driver_can_t_be_told_the_type_of_is_refused()
    {
        var document = WithTableValued(Document(), ("qty", new IrScalar(IrScalarKind.Number, null, "numeric")));

        var refusal = Assert.Single(Assert.IsType<Failed<string>>(MssqlEmitter.Emit(document)).Diagnostics);

        Assert.Equal(MssqlCodes.TableColumnCannotBeDeclared, refusal.Code);
        Assert.Equal("The function of shop.AddLines must declare the column qty of the table type shop.line list to the driver, and its type gives no driver type to declare it as.", refusal.Message);
    }
}
