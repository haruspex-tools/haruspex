using System.Globalization;
using System.Text;
using Haruspex.Emit.Mssql.Planning;
using Haruspex.Ir;
using static Haruspex.Emit.TypeScript.Printing.TypeScriptText;

namespace Haruspex.Emit.Mssql.Printing;

/// <summary>
/// Writes the planned functions as a TypeScript module: the only stage that knows TypeScript's syntax and the driver's API. It
/// decides nothing about what a function sends or reads.
/// </summary>
/// <remarks>
/// The module is self-contained, as every module haruspex writes is: its error classes and helpers are written into it rather
/// than imported from a package, so that a module builds, versions and leaves with its application alone, and several modules
/// in one application need nothing shared. Code that handles their errors tells them apart by name and kind, which are the same
/// in every module (<c>docs/decisions/0056-a-function-throws-three-kinds-of-failure.md</c>). It uses only TypeScript a type
/// stripper can erase (no parameter properties, no enums), so Node runs it as it is and <c>erasableSyntaxOnly</c> accepts it.
/// The layout is fixed, two spaces of indent and LF line endings, so the output is deterministic.
/// </remarks>
internal static class MssqlPrinter
{
    /// <summary>What every module defines: the interface a function takes, the two errors it throws, and where an issue is.</summary>
    private const string Prelude = """

        /** Anything that makes an mssql request: a ConnectionPool, a Transaction, or a test double. */
        export interface Queryable {
          request: () => sql.Request
        }

        /** One problem a schema found, as Standard Schema reports it: a message, and where in the value. */
        export interface Issue {
          readonly message: string
          readonly path?: readonly (PropertyKey | { readonly key: PropertyKey })[] | undefined
        }

        /**
         * A procedure's parameters were wrong, so nothing was sent. Code that doesn't import this module tells it by its name,
         * HaruspexParameterError, and its kind.
         */
        export class ParameterError extends Error {
          override readonly name = 'HaruspexParameterError'
          readonly kind = 'parameters'
          readonly procedure: string
          readonly issues: readonly Issue[]

          constructor(procedure: string, issues: readonly Issue[]) {
            super(`${procedure}: ${issues.map((issue) => (where(issue) ? `@${where(issue)}: ` : '') + issue.message).join('; ')}`)
            this.procedure = procedure
            this.issues = issues
          }
        }

        /**
         * What a procedure returned broke the contract its schema states: the database and this module are deployed out of step,
         * which no retry fixes. Code that doesn't import this module tells it by its name, HaruspexResultError, and its kind.
         */
        export class ResultError extends Error {
          override readonly name = 'HaruspexResultError'
          readonly kind = 'result'
          readonly procedure: string
          readonly part: string
          readonly issues: readonly Issue[]

          /** sets: whether the value checked was several result sets, so that an issue's first index is its set. */
          constructor(procedure: string, part: string, issues: readonly Issue[], sets = false) {
            super(`${procedure}, ${part}: ${issues.map((issue) => (where(issue, sets) ? `${where(issue, sets)}: ` : '') + issue.message).join('; ')}`)
            this.procedure = procedure
            this.part = part
            this.issues = issues
          }
        }

        /**
         * Where in a value an issue is, as JavaScript reads a path: each index in brackets and each key after a dot, as in
         * [0].label. In several result sets the first index is the set, named as people count them, from 1: result set 2, [0].label.
         */
        function where(issue: Issue, sets = false): string {
          const path = (issue.path ?? []).map((segment) => (typeof segment === 'object' ? segment.key : segment))
          const set = path[0]
          const inSet = sets && typeof set === 'number'
          const at = (inSet ? path.slice(1) : path).map((key) => (typeof key === 'number' ? `[${String(key)}]` : `.${String(key)}`)).join('').replace(/^\./, '')
          return inSet ? `result set ${String(set + 1)}` + (at === '' ? '' : `, ${at}`) : at
        }

        """;

    /// <summary>How a value is checked through Standard Schema: written when some function checks one.</summary>
    private const string Checking = """

        /** A schema as Standard Schema describes it, which Zod, Valibot and ArkType all implement. */
        interface Checks<T> {
          readonly '~standard': {
            readonly validate: (
              value: unknown,
            ) =>
              | { readonly value: T; readonly issues?: undefined }
              | { readonly issues: readonly Issue[] }
              | Promise<{ readonly value: T; readonly issues?: undefined } | { readonly issues: readonly Issue[] }>
          }
        }

        /** The value, checked by the schema; or the failure made from its issues, thrown. */
        async function checked<T>(schema: Checks<T>, value: unknown, fail: (issues: readonly Issue[]) => Error): Promise<T> {
          const result = await schema['~standard'].validate(value)
          if (result.issues) throw fail(result.issues)
          return result.value
        }

        """;

    /// <summary>How a FOR JSON result is read: written when some function reads one.</summary>
    private const string JsonReading = """

        /** The name SQL Server gives the one column of a top-level FOR JSON result. */
        const forJson = 'JSON_F52E2B61-18A1-11d1-B105-00805F49916B'

        /**
         * A FOR JSON result as one document, whether the pool parses JSON (parseJSON) or not: the driver joins its rows into one,
         * which is the document, or its text under the column's name. No row, or empty text, is null. Text that isn't one JSON value is
         * the failure made from what is said of it, thrown.
         */
        function readJson(set: unknown, fail: (message: string) => Error): unknown {
          const row: unknown = Array.isArray(set) ? set[0] : undefined
          if (row === undefined || row === null) return null
          if (typeof row === 'object' && !Array.isArray(row) && Object.keys(row).length === 1 && forJson in row) {
            const text: unknown = (row as Record<string, unknown>)[forJson]
            if (typeof text === 'string') {
              try {
                return text === '' ? null : JSON.parse(text)
              } catch {
                throw fail('Expected one JSON value, received text that is not: a query WITHOUT_ARRAY_WRAPPER returned more than one row, or a FOR JSON query failed partway and a CATCH hid its error')
              }
            }
          }
          return row
        }

        """;

    /// <summary>How a rowset result is read: written when some function reads one.</summary>
    private const string RowsReading = """

        /** A rowset result: its rows, or none when its statement did not run. */
        function readRows(set: unknown): unknown {
          return set ?? []
        }

        """;

    /// <summary>How a table-valued parameter is built: written when some function sends one.</summary>
    private const string TableBuilding = """

        /**
         * A table-valued parameter: the table type by its schema and name, each column declared in the type's order, and each
         * row's values in that order, since the server matches columns by place, not by name.
         */
        function table(
          schema: string,
          name: string,
          columns: readonly (readonly [string, sql.ISqlType | (() => sql.ISqlType)])[],
          rows: readonly Readonly<Record<string, unknown>>[],
        ): sql.Table {
          const value = new sql.Table()
          value.schema = schema
          value.name = name
          for (const [column, type] of columns) value.columns.add(column, type)
          for (const row of rows) value.rows.add(...columns.map(([column]) => cell(row[column])))
          return value
        }

        /**
         * A column's value as the driver takes it: a bigint as the string of its digits, which the server converts exactly, and a
         * binary value as the Buffer it is. The row's schema has already accepted the value, so any other is a fault of this module.
         */
        function cell(value: unknown): string | number | boolean | Buffer | null {
          if (typeof value === 'bigint') return value.toString()
          if (typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean' || value === null) return value
          if (Buffer.isBuffer(value)) return value
          throw new TypeError(`A table-valued parameter's column can't hold ${typeof value}: the generated module doesn't send it.`)
        }

        """;

    /// <summary>
    /// <see cref="TableBuilding"/> for a module where some column is sent as text: a column names the helper its numbers go through, and
    /// the rest of the helper is the same.
    /// </summary>
    private static readonly string ConvertingTableBuilding = TableBuilding
        .Replace("(() => sql.ISqlType)])[],", "(() => sql.ISqlType), ((value: number) => string | null)?])[],", StringComparison.Ordinal)
        .Replace(
            "  for (const row of rows) value.rows.add(...columns.map(([column]) => cell(row[column])))\n",
            """
              for (const row of rows) {
                value.rows.add(
                  ...columns.map(([column, , convert]) => {
                    const given = row[column]
                    return convert && typeof given === 'number' ? convert(given) : cell(given)
                  }),
                )
              }

            """,
            StringComparison.Ordinal);

    /// <summary>How a decimal of more than 15 digits is sent: written when some function sends one.</summary>
    private const string DecimalSending = """

        /**
         * A number as plain decimal text, its shortest digits with no exponent, which the server converts exactly. The driver would
         * write a decimal of more than 15 digits as a double's whole number of its last place, which may be another number.
         */
        function decimalText(value: number | null | undefined): string | null {
          if (value === null || value === undefined) return null
          const text = String(value)
          const [, sign = '', whole = '', places = '', exponent = ''] = /^(-?)(\d+)(?:\.(\d+))?e([+-]\d+)$/.exec(text) ?? []
          if (exponent === '') return text
          const digits = whole + places
          const point = whole.length + Number(exponent)
          if (point <= 0) return `${sign}0.${'0'.repeat(-point)}${digits}`
          return point >= digits.length ? sign + digits.padEnd(point, '0') : `${sign}${digits.slice(0, point)}.${digits.slice(point)}`
        }

        """;

    /// <summary>How a money OUTPUT parameter is sent: written, after <see cref="DecimalSending"/>, when some function has one.</summary>
    private const string MoneySending = """

        /**
         * A money as the 8 bytes it is, a whole number of ten-thousandths, for an OUTPUT parameter, whose text would come back cut to two
         * places. The whole number is read from the value's text, never multiplied out.
         */
        function moneyBytes(value: number | null | undefined): Buffer | null {
          const text = decimalText(value)
          if (text === null) return null
          const [whole = '', places = ''] = text.split('.')
          const bytes = Buffer.alloc(8)
          bytes.writeBigInt64BE(BigInt(whole + places.padEnd(4, '0')))
          return bytes
        }

        """;

    /// <summary>How an OUTPUT decimal sent as text is read: written when some function has one.</summary>
    private const string DecimalReading = """

        /** An OUTPUT decimal's text as the number nearest it. Anything else, NULL or a number, is left for the schema to check. */
        function fromDecimalText(value: unknown): unknown {
          return typeof value === 'string' && /^-?\d+(?:\.\d+)?$/.test(value) ? Number(value) : value
        }

        """;

    /// <summary>How a money OUTPUT parameter's bytes are read: written when some function has one.</summary>
    private const string MoneyReading = """

        /** An OUTPUT money's 8 bytes as the number nearest it. Anything else, NULL or a number, is left for the schema to check. */
        function fromMoneyBytes(value: unknown): unknown {
          return Buffer.isBuffer(value) && value.length === 8 ? Number(`${value.readBigInt64BE().toString()}e-4`) : value
        }

        """;

    /// <summary>
    /// How a date or time OUTPUT parameter is sent: written when some function has one. What it rests on is the driver's source: with
    /// <c>useUTC</c> on it reads a date's UTC fields, and with it off its local ones, so the two are made the same; a
    /// <c>datetimeoffset</c>'s offset it takes from <c>getTimezoneOffset</c>, and the digits past a millisecond from <c>nanosecondDelta</c>, a
    /// count of seconds. <c>OutputParameterTests</c> holds it to what arrives.
    /// </summary>
    private const string ClockTimeSending = """

        /**
         * A clock time for one of the driver's own date types. The driver sends a Date's fields, its UTC ones or, with the pool's useUTC
         * off, its local ones, so here the local fields are the UTC ones, and no time zone moves what is sent.
         */
        class ClockTime extends Date {
          /** The digits past a millisecond, in seconds, where the driver looks for them. */
          readonly nanosecondDelta: number
          private readonly east: number

          /** east: the minutes the offset sent is east of UTC. */
          constructor(time: number, nanosecondDelta: number, east: number) {
            super(time)
            this.nanosecondDelta = nanosecondDelta
            this.east = east
          }

          override getFullYear(): number {
            return this.getUTCFullYear()
          }

          override getMonth(): number {
            return this.getUTCMonth()
          }

          override getDate(): number {
            return this.getUTCDate()
          }

          override getHours(): number {
            return this.getUTCHours()
          }

          override getMinutes(): number {
            return this.getUTCMinutes()
          }

          override getSeconds(): number {
            return this.getUTCSeconds()
          }

          override getMilliseconds(): number {
            return this.getUTCMilliseconds()
          }

          override getTimezoneOffset(): number {
            return -this.east
          }
        }

        /**
         * An ISO 8601 date or time as a ClockTime, for an OUTPUT parameter, which bound as text would come back as text. Text that is
         * none, a day that doesn't exist, which JavaScript reads as a later one, and an offset past 14 hours become an invalid Date, which the
         * driver refuses before it sends anything.
         */
        function clockTime(value: string | null | undefined): Date | null {
          if (value === null || value === undefined) return null
          const parts = /^(?=\d)(\d{4}-\d{2}-\d{2})?T?(?:(\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?)?(?:Z|([+-])(\d{2}):(\d{2}))?$/.exec(value)
          const [, day = '1970-01-01', clock = '00:00:00', fraction = '', sign = '', hours = '0', minutes = '0'] = parts ?? []
          const digits = fraction.padEnd(7, '0')
          const text = `${day}T${clock}.${digits.slice(0, 3)}Z`
          const time = Date.parse(text)
          const east = (sign === '-' ? -1 : 1) * (Number(hours) * 60 + Number(minutes))
          const exists = parts !== null && !Number.isNaN(time) && new Date(time).toISOString() === text && Math.abs(east) <= 14 * 60
          return new ClockTime(exists ? time - east * 60_000 : NaN, Number(`${digits.slice(3)}e-7`), east)
        }

        """;

    /// <summary>The module as text.</summary>
    /// <param name="functions">The functions, in the module's order.</param>
    /// <param name="document">The document they were planned from, whose version and source the header says.</param>
    /// <param name="options">How the module is written.</param>
    public static string Print(IReadOnlyList<MssqlFunction> functions, IrDocument document, MssqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var output = new StringBuilder()
            .Append("// Generated by haruspex from IR ").Append(document.Version).Append(". Do not edit.\n")
            .Append("// The database module's functions: one for each procedure and query file, which runs it through the mssql driver,\n")
            .Append("// checking what goes in and what comes back. They belong on the server, which holds the connection and its credentials.\n");
        if (IrSourceText.Baseline(document.Source) is { } combined)
            output.Append("// ").Append(Comment(combined)).Append('\n');
        if (IrSourceText.Builds(document.Source) is { } builds)
            output.Append("// ").Append(Comment(builds)).Append('\n');
        if (IrSourceText.CompatibilityLevel(document.Source) is { } level)
            output.Append("// ").Append(Comment(level)).Append('\n');
        foreach (var assumed in IrSourceText.Assumptions(document.Source))
            output.Append("// ").Append(Comment(assumed)).Append('\n');
        if (options.ServerOnly)
            output.Append("import 'server-only'\n");
        output.Append("import sql from 'mssql'\n");
        Imports(output, functions, options.SchemaModule);

        // Each helper only where a function uses it: a linter reports one that nothing calls.
        output.Append(Prelude);
        if (functions.Any(f => f.TakesParameters || f.Results is not [] || f.HasOutput))
            output.Append(Checking);
        if (functions.Any(f => f.Results?.Contains(IrEncoding.Json) == true))
            output.Append(JsonReading);
        if (functions.Any(f => f.Results?.Contains(IrEncoding.Rowset) == true))
            output.Append(RowsReading);
        if (functions.Any(f => f.Bindings.Any(b => b.Table is not null)))
            output.Append(functions.Any(f => f.Bindings.Any(b => b.Table?.Columns.Any(c => Sending(c.Type) is not null) == true)) ? ConvertingTableBuilding : TableBuilding);
        var bound = functions.SelectMany(f => f.Bindings).ToList();
        var sent = bound.Select(b => b.Type).Concat(bound.SelectMany(b => b.Table?.Columns.Select(c => c.Type) ?? [])).Select(t => t?.Conversion).ToHashSet();
        var received = bound.Where(b => b.IsOutput).Select(b => b.Type?.Conversion).ToHashSet();
        if (sent.Contains(Conversion.Text) || sent.Contains(Conversion.MoneyBytes))
            output.Append(DecimalSending);
        if (sent.Contains(Conversion.MoneyBytes))
            output.Append(MoneySending);
        if (sent.Contains(Conversion.ClockTime))
            output.Append(ClockTimeSending);
        if (received.Contains(Conversion.Text))
            output.Append(DecimalReading);
        if (received.Contains(Conversion.MoneyBytes))
            output.Append(MoneyReading);
        foreach (var function in functions)
            Function(output, function, options.RefusesExtraResultSets, IrFieldText.Of(document, function.Procedure, options.Comments));
        return output.ToString();
    }

    /// <summary>
    /// A line for each parameter the function leaves out (<see cref="MssqlFunction.LeftOut"/>), for whoever would give it, and one for a caller
    /// whose value has the schema's own type, which holds it and so doesn't compile here.
    /// </summary>
    private static IEnumerable<string> LeftOut(MssqlFunction function) => function.LeftOut.Count == 0
        ? []
        : [
            .. function.LeftOut.Select(key =>
                $"Takes no {key.Replace("@", "\\@", StringComparison.Ordinal)}, an OUTPUT parameter no type of the mssql driver is known to receive: its default applies, and what the procedure sets it to doesn't come back."),
            $"A {SchemaModuleNames.Parameters(function.Procedure.Name)}, as its schema's parse returns, may hold {(function.LeftOut.Count == 1 ? "it" : "them")}, so TypeScript refuses one here: pass its other properties.",
        ];

    /// <summary>The parameters' type: the schema module's, with no value possible for a parameter left out. <c>Omit</c> alone would take a variable that holds one.</summary>
    private static string ParametersType(MssqlFunction function) =>
        "types." + SchemaModuleNames.Parameters(function.Procedure.Name)
            + (function.LeftOut.Count == 0 ? "" : " & { " + string.Join("; ", function.LeftOut.Select(key => (IrIdentifiers.IsIdentifier(key) ? key : SingleQuoted(key)) + "?: never")) + " }");

    /// <summary>The type of what the <c>OUTPUT</c> parameters hold: the schema module's, without those left out.</summary>
    private static string OutputType(MssqlFunction function)
    {
        var type = "types." + SchemaModuleNames.Output(function.Procedure.Name);
        return function.LeftOut.Count == 0 ? type : $"Omit<{type}, {string.Join(" | ", function.LeftOut.Select(SingleQuoted))}>";
    }

    /// <summary>
    /// The schemas the functions use, by name and sorted, and the types through one namespace, <c>types</c>, both from the schema
    /// module. A type is named for its procedure, and so, under camel-case naming, is the procedure's function, which a named
    /// import of the type would clash with.
    /// </summary>
    private static void Imports(StringBuilder output, IReadOnlyList<MssqlFunction> functions, string module)
    {
        var values = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var function in functions)
        {
            var name = function.Procedure.Name;
            if (function.Results is not [])
                values.Add(SchemaModuleNames.ResultsSchema(name));
            if (function.TakesParameters)
                values.Add(SchemaModuleNames.ParametersSchema(name));
            if (function.HasOutput)
                values.Add(SchemaModuleNames.OutputSchema(name));
        }

        if (values.Count == 0)
            return;
        output.Append("import type * as types from ").Append(SingleQuoted(module)).Append('\n')
            .Append("import {\n");
        foreach (var value in values)
            output.Append("  ").Append(value).Append(",\n");
        output.Append("} from ").Append(SingleQuoted(module)).Append('\n');
    }

    /// <summary>
    /// What a query file's function sends before the file's text, on its first line: the two options the file was read with, which
    /// a query file, unlike a module, keeps none of from a creation. Each holds only for the call (observed:
    /// <c>The_options_a_query_file_is_sent_with_decide_its_parse_last_only_for_the_call_and_move_no_line</c>), and on the first line
    /// it moves no line an error names (docs/decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md).
    /// </summary>
    internal const string QueryOptions = "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ";

    /// <summary>
    /// One function: check the parameters before the connection is touched, bind each, execute, and check what comes back. The
    /// driver's own error, a <c>RequestError</c>, passes through as it is. When every parameter may be left out, so may the
    /// parameters' object.
    /// </summary>
    /// <param name="output">Where the module is written.</param>
    /// <param name="function">The function.</param>
    /// <param name="refusesExtraSets">Whether it refuses a result set after those its procedure lists.</param>
    /// <param name="explanation">Why its results are what they are, a sentence a line, for its comment (<see cref="IrFieldText"/>).</param>
    private static void Function(StringBuilder output, MssqlFunction function, bool refusesExtraSets, IReadOnlyList<string> explanation)
    {
        var procedure = function.Procedure;
        var id = SingleQuoted(procedure.Id);
        var name = procedure.Name;
        var fields = Fields(function).ToList();

        var what = (function.Batch is null ? "Calls " : "Runs the query file ") + procedure.Id + ".";
        string[] lines = [.. DescriptionLines(procedure.Description), what, .. LeftOut(function), .. explanation];
        output.Append('\n').Append(Documentation(lines, ""));
        output
            .Append("export async function ").Append(function.Name).Append("(db: Queryable")
            .Append(function.TakesParameters ? ", params: " + ParametersType(function) + (function.Bindings.All(b => b.OnlyWhenGiven) ? " = {}" : "") : "")
            .Append("): Promise<").Append(
                function.ReturnsNothing ? "void"
                : function.ReturnsResultAlone ? fields[0].Type
                : "{ " + string.Join("; ", fields.Select(f => f.Name + ": " + f.Type)) + " }").Append("> {\n");

        if (function.TakesParameters)
        {
            output.Append("  const p = await checked(").Append(SchemaModuleNames.ParametersSchema(name))
                .Append(", params, (issues) => new ParameterError(").Append(id).Append(", issues))\n");
        }

        // The type refuses a value, and this one that reaches the function without a type: dropped, its caller would think it sent.
        foreach (var key in function.LeftOut)
        {
            output.Append("  if (").Append(Parameter(key)).Append(" !== undefined) throw new ParameterError(").Append(id)
                .Append(", [{ message: 'Must be left out: no type of the mssql driver is known to receive this OUTPUT parameter, so no value is sent for it', path: [")
                .Append(SingleQuoted(key)).Append("] }])\n");
        }

        // A request takes either option from the pool while its own is null, and under either the driver hands the function no rows it can
        // read: with stream it gives them, and the database's error, as events alone; with arrayRowMode each row is an array.
        output.Append("  const request = db.request()\n  request.stream = false\n  request.arrayRowMode = false\n");

        // A query file runs through sp_executesql: its text, and its parameters' declarations, are sp_executesql's own first
        // two parameters, and each of the query's is passed beside them by name, converted by the server to its declared type.
        // The text is sent after QueryOptions, which sets the two options it was read with, whatever the pool's are.
        if (function.Batch is var (text, declaration))
        {
            output.Append("  request.input('stmt', sql.NVarChar(sql.MAX), ").Append(SingleQuoted(QueryOptions + text)).Append(")\n");
            if (declaration.Length > 0)
                output.Append("  request.input('params', sql.NVarChar(sql.MAX), ").Append(SingleQuoted(declaration)).Append(")\n");
        }

        foreach (var binding in function.Bindings)
            output.Append("  ").Append(Bind(binding)).Append('\n');
        var counted = SetCount(function, refusesExtraSets);
        output.Append(function.ReturnsNothing && counted is null ? "  await" : "  const response = await").Append(" request.execute(").Append(function.Batch is null ? SingleQuoted(function.Executed ?? procedure.Id) : "'sys.sp_executesql'").Append(")\n");

        if (function.Results is not [] || counted is not null)
            output.Append("  const sets = response.recordsets as unknown as readonly unknown[]\n");
        if (counted is var (condition, expected))
        {
            output.Append("  if (").Append(condition).Append(") throw new ResultError(").Append(id).Append(", 'the results', [{ message: `")
                .Append(expected).Append(", received ${String(sets.length)}` }])\n");
        }

        switch (function.Results)
        {
            case null:
                output.Append("  const result = await checked(").Append(SchemaModuleNames.ResultsSchema(name)).Append(", sets, ").Append(Fail(id, "the results")).Append(")\n");
                break;

            // Named sets are checked as one object, so an issue's path starts with its set's name.
            case var named when procedure.SetNames is { } sets:
                output.Append("  const result = await checked(").Append(SchemaModuleNames.ResultsSchema(name)).Append(", { ")
                    .Append(string.Join(", ", named.Select((encoding, i) => sets[i] + ": " + Read(id, encoding, i, SingleQuoted(sets[i]))))).Append(" }, ")
                    .Append(Fail(id, "the results")).Append(")\n");
                break;
            case []:
                break;
            case [var only]:
                output.Append("  const result = await checked(").Append(SchemaModuleNames.ResultsSchema(name)).Append(", ").Append(Read(id, only, 0)).Append(", ").Append(Fail(id, "the results")).Append(")\n");
                break;
            case var many:
                output.Append("  const [").Append(string.Join(", ", many.Select((_, i) => Result(i)))).Append("] = await checked(")
                    .Append(SchemaModuleNames.ResultsSchema(name)).Append(", [").Append(string.Join(", ", many.Select((encoding, i) => Read(id, encoding, i, Count(i), sets: true)))).Append("], ")
                    .Append(Fail(id, "the results", sets: true)).Append(")\n");
                break;
        }

        if (function.HasOutput)
        {
            output.Append("  const output = await checked(").Append(SchemaModuleNames.OutputSchema(name)).Append(", ").Append(Received(function)).Append(", ")
                .Append(Fail(id, "the OUTPUT parameters")).Append(")\n");
        }

        if (function.ReturnsResultAlone)
            output.Append("  return result\n");
        else if (!function.ReturnsNothing)
            output.Append("  return { ").Append(string.Join(", ", fields.Select(f => f.Value))).Append(" }\n");
        output.Append("}\n");
    }

    /// <summary>
    /// What a function hands back (<see cref="MssqlFunction.Returned"/>), each with its type and the value it is: a named set by
    /// its name, an unnamed one by its place among the sets, the <c>OUTPUT</c> parameters, and the return code.
    /// </summary>
    private static IEnumerable<(string Name, string Type, string Value)> Fields(MssqlFunction function)
    {
        var results = "types." + SchemaModuleNames.Results(function.Procedure.Name);
        var sets = function.Results is { Count: > 1 };
        return function.Returned.Select((name, i) => name switch
        {
            "output" => (name, OutputType(function), name),
            "returnValue" => (name, "number", "returnValue: response.returnValue as number"),

            // The sets come first, so a set's place among the fields is its place among the sets. A set's name is never output
            // or returnValue: FunctionPlanner refuses one (MssqlFunction.KeysBesideSets).
            _ when function.NamesSets => (name, $"{results}['{name}']", $"{name}: result.{name}"),
            _ => (name, sets ? $"{results}[{i.ToString(CultureInfo.InvariantCulture)}]" : results, name),
        });
    }

    /// <summary>
    /// The check on how many result sets arrived, as a condition that fails and what was expected; or null, when any number
    /// will do. Fewer than every call returns (<see cref="MssqlFunction.SetsAlwaysReturned"/>) always fails: a set the IR says
    /// arrives, read as <c>[]</c>, would pass a schema of any number of rows. More than the procedure lists fails only when
    /// <paramref name="refusesExtraSets"/>; otherwise the function reads the sets it knows and ignores any after them
    /// (<c>docs/decisions/0063-a-function-ignores-result-sets-after-those-it-knows.md</c>). Results that can't be listed are
    /// handed over as they arrive, and not counted.
    /// </summary>
    private static (string Condition, string Expected)? SetCount(MssqlFunction function, bool refusesExtraSets)
    {
        if (function.Results is not { } results)
            return null;
        var fewest = function.SetsAlwaysReturned;
        int? most = refusesExtraSets ? results.Count : null;
        return (fewest, most) switch
        {
            (0, null) => null,
            (var low, null) => ($"sets.length < {Count(low)}", $"Expected at least {Sets(low)}"),
            (0, 0) => ("sets.length > 0", "Expected no result sets"),
            (0, var high) => ($"sets.length > {Count(high.Value)}", $"Expected at most {Sets(high.Value)}"),
            (var low, var high) when low == high => ($"sets.length !== {Count(low)}", $"Expected exactly {Sets(low)}"),
            (var low, var high) => ($"sets.length < {Count(low)} || sets.length > {Count(high.Value)}", $"Expected between {Count(low)} and {Count(high.Value)} result sets"),
        };
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    /// <summary>A number of result sets in words: "one result set", "2 result sets".</summary>
    private static string Sets(int count) => count == 1 ? "one result set" : Count(count) + " result sets";

    private static string Result(int index) => "result" + (index + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// How the result set at <paramref name="index"/> is read, by its encoding. Of several, the failure of one that is no JSON has the
    /// set's <paramref name="key"/> in the value checked as its path, as an issue of its schema would.
    /// </summary>
    private static string Read(string id, IrEncoding encoding, int index, string? key = null, bool sets = false) =>
        encoding != IrEncoding.Json ? $"readRows(sets[{Count(index)}])"
        : $"readJson(sets[{Count(index)}], (message) => new ResultError({id}, 'the results', [{{ message{(key is null ? "" : $", path: [{key}]")} }}]{(sets ? ", true" : "")}))";

    /// <summary>
    /// The failure a check of <paramref name="part"/> throws; with <paramref name="sets"/>, of several result sets, whose
    /// message names each issue's set by its place.
    /// </summary>
    private static string Fail(string id, string part, bool sets = false) =>
        "(issues) => new ResultError(" + id + ", " + SingleQuoted(part) + ", issues" + (sets ? ", true" : "") + ")";

    /// <summary>
    /// The <c>OUTPUT</c> parameters' values as their schema reads them: as the driver hands them over, but for a number bound as text
    /// or bytes, which is read back as one. One left out isn't there to read, and must not become a key.
    /// </summary>
    private static string Received(MssqlFunction function)
    {
        var read = function.Bindings.Where(b => b is { IsOutput: true, Type.Conversion: Conversion.Text or Conversion.MoneyBytes }).Select(b =>
        {
            var key = SingleQuoted(b.Key);
            var (name, value) = IrIdentifiers.IsIdentifier(b.Key) ? (b.Key, "response.output." + b.Key) : (key, $"response.output[{key}]");
            var entry = $"{name}: {(b.Type is { Conversion: Conversion.Text } ? "fromDecimalText" : "fromMoneyBytes")}({value})";
            return b.OnlyWhenGiven ? $"...({key} in response.output ? {{ {entry} }} : {{}})" : entry;
        }).ToList();
        return read.Count == 0 ? "response.output" : $"{{ ...response.output, {string.Join(", ", read)} }}";
    }

    /// <summary>The helper that makes what a value is sent as, or null for one sent as it is.</summary>
    private static string? Sending(DriverType? type) => type?.Conversion switch
    {
        Conversion.Text => "decimalText",
        Conversion.MoneyBytes => "moneyBytes",
        Conversion.ClockTime => "clockTime",
        _ => null,
    };

    /// <summary>
    /// How one parameter is bound: <c>input</c>, or <c>output</c> so that its value comes back; only when given, for one the
    /// caller may leave out (<see cref="Binding.OnlyWhenGiven"/>).
    /// </summary>
    private static string Bind(Binding binding)
    {
        var key = SingleQuoted(binding.Key);
        var value = Parameter(binding.Key);
        var call = binding.Table is { } table
            ? $"request.input({key}, table({SingleQuoted(table.Schema)}, {SingleQuoted(table.Name)}, [{string.Join(", ", table.Columns.Select(c => $"[{SingleQuoted(c.Name)}, {Type(c.Type)}{(Sending(c.Type) is { } convert ? ", " + convert : "")}]"))}], {value}))"
            : $"request.{(binding.IsOutput ? "output" : "input")}({key}, {(binding.Type is { } type ? Type(type) + ", " : "")}{(Sending(binding.Type) is { } convert ? $"{convert}({value})" : value)})";
        return binding.OnlyWhenGiven ? $"if ({value} !== undefined) {call}" : call;
    }

    /// <summary>The checked parameter of that key.</summary>
    private static string Parameter(string key) => "p" + (IrIdentifiers.IsIdentifier(key) ? "." + key : "[" + SingleQuoted(key) + "]");

    private static string Type(DriverType type) =>
        "sql." + type.Name + (type.Arguments.Count == 0 ? "" : "(" + string.Join(", ", type.Arguments.Select(a => a == "MAX" ? "sql.MAX" : a)) + ")");
}
