// Calls procedures through the functions haruspex generates (haruspex.mssql.ts, with the Zod module beside it, or each module's
// functions file of a split module, with its Zod file and the shared one beside them), as an
// application does: the differential tests' end-to-end check of the database module (GeneratedFunctionTests) and of its
// failures (MssqlFunctionTests) run through this.
//
// It is called with a folder holding functions.json:
//
//   { "setup": ["<batch>", …],
//     "calls": [{ "name", "function", "params" (or absent), "parseJson", "db": "transaction" or "untouchable", "timeZone" (or absent), "sets" }],
//     "functions": ["<functions file>", …] (haruspex.mssql.ts when absent),
//     "useUTC": the pool's setting (the driver's own, true, when absent),
//     "options": more of the pool's options, such as { "enableAnsiNull": false } (the driver's own when absent) }
//
// Everything runs in one transaction, which is rolled back at the end, and each call is given the transaction as its
// connection, or, with "untouchable", an object whose request() throws, to prove nothing touched it. A call with a "timeZone" runs
// with the process's TZ set to it, which is where the driver would turn a date it is given as one into the server's. A parameter's value
// written { "bigInt": "<digits>" }, at any depth, is passed as a JavaScript bigint, one written { "bytes": "<base64>" } as a
// Buffer, one written { "js": "NaN" } (or "Infinity", "-Infinity", "-0") as that number, one written
// { "expression": "<JavaScript>" } as what the expression gives, a value JSON can't hold or not briefly, and one written
// { "parsedFrom": ["<call>", <key or index>, …] } as JSON.parse of the string an earlier call returned at that path, as an
// application passes on JSON text a result handed it. The connection is given in HARUSPEX_DRIVER_CONFIG.
//
// It writes observed.json beside: { "calls": [{ "name", "minutesEast", "value" and "past", or "error", and "sets" for a call that asks
// for them }] }, "sets" each result set's rows as the driver gave them to the function, a Date written { "$date": "<ISO 8601>" } and a
// Buffer { "$bytes": "<base64>" }, "minutesEast" the offset of the
// zone the call ran in on 1 July 2026, "past" the ten-millionths of a second past a millisecond of each date in the value, which its ISO
// string leaves out, by its path ("output.at"), and an error as { "name", "kind", "message",
// "procedure", "part", "issues", "number", "code", "procName", "isRequestError", "preceding", "lineNumber" }: "lineNumber" the line
// of the batch the server named, and "preceding" the numbers of the server's
// errors the driver's error carries before it (precedingErrors), as for a row a table-valued parameter's type refuses.
import { register } from 'node:module'
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'
import sql from 'mssql'

register('./ts-resolve.mjs', import.meta.url)

const folder = process.argv[2]
const { setup, calls, functions: files = ['haruspex.mssql.ts'], useUTC, options } = JSON.parse(await readFile(path.join(folder, 'functions.json'), 'utf8'))
const functions = {}
for (const file of files) Object.assign(functions, await import(pathToFileURL(path.resolve(folder, file)).href))

// What each call returned, by its name, for { "parsedFrom" }.
const returned = new Map()
const numbers = { NaN, Infinity, '-Infinity': -Infinity, '-0': -0 }
const parsedFrom = ([name, ...path]) => {
  if (!returned.has(name)) throw new Error(`no value returned by the call ${name}`)
  const text = path.reduce((value, step) => value?.[step], returned.get(name))
  if (typeof text !== 'string') throw new Error(`the call ${name} returned no string at ${path.join('.')}`)
  return JSON.parse(text)
}

// At any depth, so that a table-valued parameter's rows may hold one.
const argument = (value) =>
  Array.isArray(value)
    ? value.map(argument)
    : value !== null && typeof value === 'object'
      ? 'bigInt' in value
        ? BigInt(value.bigInt)
        : 'bytes' in value
          ? Buffer.from(value.bytes, 'base64')
          : 'js' in value
            ? numbers[value.js]
            : 'expression' in value
              ? new Function(`return (${value.expression})`)()
              : 'parsedFrom' in value
                ? parsedFrom(value.parsedFrom)
                : Object.fromEntries(Object.entries(value).map(([k, v]) => [k, argument(v)]))
      : value

// A value as JSON can hold it: a Date as its ISO string, a bigint as its digits, a Buffer as { "bytes": "<base64>" }.
const plain = (value) =>
  JSON.parse(JSON.stringify(value, (_, v) =>
    typeof v === 'bigint' ? v.toString() : v !== null && typeof v === 'object' && v.type === 'Buffer' && Array.isArray(v.data) ? { bytes: Buffer.from(v.data).toString('base64') } : v))

// What a date's ISO string leaves out: the driver keeps the digits past a millisecond beside it, in seconds.
const past = (value, at = []) =>
  value instanceof Date
    ? { [at.join('.')]: Math.round((value.nanosecondsDelta ?? 0) * 1e7) }
    : value !== null && typeof value === 'object' && !Buffer.isBuffer(value)
      ? Object.assign({}, ...Object.entries(value).map(([key, held]) => past(held, [...at, key])))
      : {}

// A result set's rows as JSON can hold them.
const written = (value) =>
  value instanceof Date
    ? { $date: value.toISOString() }
    : Buffer.isBuffer(value)
      ? { $bytes: value.toString('base64') }
      : Array.isArray(value)
        ? value.map(written)
        : value !== null && typeof value === 'object'
          ? Object.fromEntries(Object.entries(value).map(([key, held]) => [key, written(held)]))
          : value
// The transaction, with the result sets of each request made through it given to `seen`.
const watched = (seen) => ({
  request: () => {
    const request = transaction.request()
    for (const way of ['execute', 'query', 'batch']) {
      const ask = request[way].bind(request)
      request[way] = async (...args) => {
        const result = await ask(...args)
        seen(result.recordsets.map((recordset) => written([...recordset])))
        return result
      }
    }
    return request
  },
})

// Sets the process's TZ, or leaves it unset when it was: assigned undefined, it would be the string "undefined", a zone Node reads
// as UTC, so every call would run in UTC whatever the machine's zone.
const inZone = (timeZone) => {
  if (timeZone === undefined) delete process.env.TZ
  else process.env.TZ = timeZone
}

const config = JSON.parse(process.env.HARUSPEX_DRIVER_CONFIG)
if (typeof useUTC === 'boolean') config.options.useUTC = useUTC
if (options) Object.assign(config.options, options)
const pool = await new sql.ConnectionPool(config).connect()
const transaction = new sql.Transaction(pool)
await transaction.begin()
const observed = []
try {
  for (const batch of setup) await new sql.Request(transaction).batch(batch)

  const zone = process.env.TZ
  for (const call of calls) {
    pool.config.parseJSON = call.parseJson ?? false
    pool.config.stream = call.stream ?? false
    pool.config.arrayRowMode = call.arrayRowMode ?? false
    inZone(call.timeZone ?? zone)
    const db = call.db === 'untouchable' ? { request: () => { throw new Error('the connection was touched') } } : call.sets ? watched((sets) => (entry.sets = sets)) : transaction
    // The zone's offset from UTC on a summer's day, in minutes east, so a test can see which zone the call ran in.
    const entry = { name: call.name, minutesEast: -new Date(Date.UTC(2026, 6, 1)).getTimezoneOffset() }
    try {
      const fn = functions[call.function]
      if (typeof fn !== 'function') throw new Error(`no function ${call.function}`)
      // A function of nothing to hand back returns undefined, which JSON has no form for: written null, as a FOR JSON result over
      // no rows is.
      const value = call.params == null ? await fn(db) : await fn(db, argument(call.params))
      entry.value = value === undefined ? null : plain(value)
      entry.past = past(value)
      returned.set(call.name, entry.value)
    } catch (error) {
      entry.error = {
        name: error.name,
        kind: error.kind ?? null,
        message: error.message,
        procedure: error.procedure ?? null,
        part: error.part ?? null,
        issues: (error.issues ?? []).map((issue) => ({ message: issue.message, path: (issue.path ?? []).map((s) => String(typeof s === 'object' ? s.key : s)) })),
        number: typeof error.number === 'number' ? error.number : null,
        code: typeof error.code === 'string' ? error.code : null,
        procName: error.procName ?? null,
        isRequestError: error instanceof sql.RequestError,
        preceding: Array.isArray(error.precedingErrors) ? error.precedingErrors.map((e) => e.number) : [],
        lineNumber: typeof error.lineNumber === 'number' ? error.lineNumber : null,
      }
    }

    observed.push(entry)
  }
} finally {
  await transaction.rollback().catch((error) => {
    if (error.code !== 'EABORT') throw error
  })
  await pool.close()
}

await writeFile(path.join(folder, 'observed.json'), JSON.stringify({ calls: observed }, null, 2))
