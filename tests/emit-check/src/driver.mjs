// Calls SQL Server through the mssql driver, as an application does, and writes down what the driver hands over: the
// differential tests' observations of the driver (MssqlDriverObservationTests) and their proof that the generated Zod
// accepts it (MssqlDriverAcceptanceTests) run through this.
//
// It is called with a folder holding driver.json:
//
//   { "module": "<file>.zod.ts" or null,
//     "setup": ["<batch>", …],
//     "calls": [{ "name", "parseJson", "batch" or "procedure" with "parameters", and optionally "timeZone" and "check" }],
//     "useUTC": the pool's setting (the driver's own, true, when absent) }
//
// A parameter's value is sent as it is, for the driver to choose its type, or given as { "type", "args", "value" } to send it
// with one of the driver's types, sql[type](...args) with "MAX" for sql.MAX, as a generated function does; a value JSON can't hold is written
// { "js": "NaN" } (or "Infinity", "-Infinity", "-0"), a bigint { "bigInt": "<digits>" }, a Buffer { "bytes": "<base64>" }, a plain
// Uint8Array, which a Buffer is, { "uint8Array": "<base64>" }, a Float32Array { "float32Array": [<numbers>] }, and a
// Date of a clock time, whatever the zone, { "clockTime": "<ISO 8601, no offset>" }. A value
// written { "stringify": <value> } is sent as JSON.stringify's text of that value, its "js" values read first at any depth, as a
// generated function sends JSON it takes as a value; one written { "number": <number>, "asText": "<text>" } is sent as the text, as a
// generated function sends a decimal of more than 15 digits; a schema the call "accepts" parses the value itself, and a table's rows as
// objects of its columns by name. A table-valued parameter is given as { "table": { "schema", "name",
// "columns": [{ "name", "type", "args" }], "rows": [[…], …] } }, sent as an sql.Table of those columns, in that order. An OUTPUT
// parameter is given as { "output": { "type", "args" } }, bound with request.output and no value. A call with a "timeZone" runs with the process's TZ set to it, which
// is where the driver turns a Date into the server's date and time. A call with "accepts": "<schema>" also parses its
// parameters' values, as an object by name, with that schema of the module, and writes whether it accepted them: through
// Standard Schema, which a Zod and a Valibot schema both implement, so either module may be the one run.
//
// Everything runs in one transaction, which is rolled back at the end (unless driver.json says "transaction": false, for a database
// of the test's own), so the setup may create tables and procedures (the
// tests hold the database alone while it runs). Each call runs with the driver's parseJSON setting as it says: the
// driver reads it from the pool's config at each request. A call with "check": { "schema", "results", "readJson" } also
// reads its result sets as an application would and parses them with that schema of the module. A rowset is its
// recordset, or [] when its statement did not run; a JSON result is read by readJson, the body of a function of `result`
// (an object holding that result set as its `recordset`), which the test takes from the project's README, so that what is
// proved is the code a reader pastes.
//
// It writes observed.json beside: { "calls": [{ "name", "recordsets": [{ "columns", "rows" }], "returnValue", "output", "error", "check", "accepted" }] },
// "output" the OUTPUT parameters' values by name as the driver hands them over,
// an error as { "code", "number", "message", "preceding" }, "preceding" the numbers of the server's errors the driver's carries.
// The connection is given in HARUSPEX_DRIVER_CONFIG, the mssql config as JSON, never on the command line.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'
import sql from 'mssql'

const folder = process.argv[2]
const { useUTC, module, setup, calls, transaction: inTransaction = true } = JSON.parse(await readFile(path.join(folder, 'driver.json'), 'utf8'))
const schemas = module ? await import(pathToFileURL(path.resolve(folder, module)).href) : {}

// The numbers JSON can't hold, by name.
const numbers = { NaN, Infinity, '-Infinity': -Infinity, '-0': -0 }
// A value with its "js" numbers read, at any depth.
const revived = (value) =>
  Array.isArray(value)
    ? value.map(revived)
    : value !== null && typeof value === 'object'
      ? 'js' in value
        ? numbers[value.js]
        : Object.fromEntries(Object.entries(value).map(([k, v]) => [k, revived(v)]))
      : value
// A clock time as a generated function sends one: a Date whose local fields are its UTC ones.
class ClockTime extends Date {
  getFullYear() { return this.getUTCFullYear() }
  getMonth() { return this.getUTCMonth() }
  getDate() { return this.getUTCDate() }
  getHours() { return this.getUTCHours() }
  getMinutes() { return this.getUTCMinutes() }
  getSeconds() { return this.getUTCSeconds() }
  getMilliseconds() { return this.getUTCMilliseconds() }
  getTimezoneOffset() { return 0 }
}
// The values JSON can't hold, by name.
const special = (value) =>
  value !== null && typeof value === 'object' && !Array.isArray(value)
    ? 'js' in value
      ? numbers[value.js]
      : 'stringify' in value
        ? JSON.stringify(revived(value.stringify))
        : 'bytes' in value
          ? Buffer.from(value.bytes, 'base64')
          : 'uint8Array' in value
            ? new Uint8Array(Buffer.from(value.uint8Array, 'base64'))
            : 'float32Array' in value
              ? new Float32Array(value.float32Array)
              : 'asText' in value
                ? value.asText
                : 'clockTime' in value
                  ? new ClockTime(`${value.clockTime}Z`)
                  : BigInt(value.bigInt)
    : value
// A value sent with no type, for the driver to choose one: as it is, but for the markers of a number, a Float32Array and text to
// stringify, which only a value without a type has had a use for.
const untyped = (value) =>
  value !== null && typeof value === 'object' && !Array.isArray(value) && ('js' in value || 'stringify' in value || 'float32Array' in value) ? special(value) : value
// What a schema the call accepts parses: the value a caller passes, which for { "stringify" } is the value, not its text, and for
// { "asText" } the number, and for { "table" } its rows, each an object of its columns by name, as a generated function's caller passes them.
const given = (value) =>
  value !== null && typeof value === 'object' && 'stringify' in value
    ? revived(value.stringify)
    : value !== null && typeof value === 'object' && 'asText' in value
      ? value.number
      : value !== null && typeof value === 'object' && 'table' in value
        ? value.table.rows.map((row) => Object.fromEntries(value.table.columns.map((column, i) => [column.name, given(row[i])])))
        : special(value)
const plain = (value) => (value !== null && typeof value === 'object' && 'type' in value ? value.value : value)
const zone = process.env.TZ
// Sets the process's TZ, or leaves it unset when it was: assigned undefined, it would be the string "undefined", a zone Node reads
// as UTC.
const inZone = (timeZone) => {
  if (timeZone === undefined) delete process.env.TZ
  else process.env.TZ = timeZone
}
const driverType = (typed) => (typed.args ? sql[typed.type](...typed.args.map((a) => (a === 'MAX' ? sql.MAX : a))) : sql[typed.type])

const config = JSON.parse(process.env.HARUSPEX_DRIVER_CONFIG)
if (typeof useUTC === 'boolean') config.options.useUTC = useUTC
const pool = await new sql.ConnectionPool(config).connect()
// Without one (driver.json's "transaction": false, for a database of the test's own), each statement commits, so a call the server
// refuses in a way that dooms a transaction leaves the calls after it to run.
const transaction = inTransaction ? new sql.Transaction(pool) : pool
if (inTransaction) await transaction.begin()
const observed = []
try {
  for (const batch of setup) await new sql.Request(transaction).batch(batch)

  for (const call of calls) {
    pool.config.parseJSON = call.parseJson
    inZone(call.timeZone ?? zone)
    const request = new sql.Request(transaction)
    const entry = { name: call.name, recordsets: [], error: null, check: null, accepted: null }
    if (call.accepts) {
      const values = Object.fromEntries(Object.entries(call.parameters ?? {}).map(([name, value]) => [name, given(plain(value))]))
      entry.accepted = schemas[call.accepts]['~standard'].validate(values).issues === undefined
    }
    let result
    try {
      if (call.procedure) {
        for (const [name, value] of Object.entries(call.parameters ?? {})) {
          if (value !== null && typeof value === 'object' && 'output' in value) {
            request.output(name, driverType(value.output))
          } else if (value !== null && typeof value === 'object' && 'table' in value) {
            const table = new sql.Table()
            table.schema = value.table.schema
            table.name = value.table.name
            for (const column of value.table.columns) table.columns.add(column.name, driverType(column))
            for (const row of value.table.rows) table.rows.add(...row.map(special))
            request.input(name, table)
          } else if (value !== null && typeof value === 'object' && 'type' in value) {
            request.input(name, driverType(value), special(value.value))
          } else {
            request.input(name, untyped(value))
          }
        }
        result = await request.execute(call.procedure)
      } else {
        result = await request.query(call.batch)
      }
    } catch (error) {
      entry.error = {
        code: error.code ?? null,
        number: typeof error.number === 'number' ? error.number : null,
        message: error.message,
        preceding: Array.isArray(error.precedingErrors) ? error.precedingErrors.map((e) => e.number) : [],
      }
    }

    if (result) {
      entry.returnValue = result.returnValue ?? null
      entry.output = result.output ?? {}
      entry.recordsets = result.recordsets.map((recordset) => ({ columns: Object.keys(recordset.columns), rows: [...recordset] }))
      if (call.check) {
        const { schema, results, readJson } = call.check
        const json = new Function('result', readJson)
        try {
          const values = results.map((encoding, k) =>
            encoding === 'rowset' ? (result.recordsets[k] ?? []) : json({ recordset: result.recordsets[k] }))
          const parsed = schemas[schema].safeParse(values.length === 1 ? values[0] : values)
          entry.check = parsed.success
            ? { success: true, issues: [] }
            : { success: false, issues: parsed.error.issues.slice(0, 10).map((i) => `${i.path.join('.')}: ${i.message}`) }
        } catch (error) {
          // The application's own read threw, before any schema saw the value.
          entry.check = { success: false, issues: [`reading the result threw ${error.message}`] }
        }
      }
    }

    observed.push(entry)
  }
} finally {
  // An error that breaks the stream (a value longer than the length it was sent with) aborts the transaction, and the
  // server has rolled it back already.
  if (inTransaction) await transaction.rollback().catch((error) => {
    if (error.code !== 'EABORT') throw error
  })
  await pool.close()
}

await writeFile(path.join(folder, 'observed.json'), JSON.stringify({ calls: observed }, null, 2))
