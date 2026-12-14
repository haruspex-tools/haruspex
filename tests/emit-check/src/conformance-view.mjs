// Holds what the conformance kit hands a backend in its mssql view to what the mssql driver gave a generated function
// (GeneratedFunctionTests): `node src/conformance-view.mjs <folder>`. The folder's cases.json is { "runs": [{ "rows", "document", "run",
// "sets" }] }: a recorded file, its IR's file, a run in it, and that run's result sets as functions.mjs writes them. Each value must
// be the same, of the same JavaScript type.
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import path from 'node:path'
import { readIr } from '../../../packaging/npm/ir/index.mjs'
import { mayBe } from '../../../packaging/npm/ir/lib/excluded.mjs'
import { handedOver, resultsOf, runsOf } from '../../../packaging/npm/ir/lib/views.mjs'

const revive = (_, value) => {
  if (value === null || typeof value !== 'object' || Object.keys(value).length !== 1) return value
  return '$date' in value ? new Date(value.$date) : '$bytes' in value ? Buffer.from(value.$bytes, 'base64') : value
}
// The one difference the kit has, since no recorded type names a code page: a byte that a varchar's code page gives no character is
// U+FFFD from the driver, and the control character SQL Server makes of it in the kit.
const undefinedBytes = (kit, driver) => {
  if (typeof kit === 'string' && typeof driver === 'string') return driver.includes('\ufffd') ? kit.replace(/[\u0080-\u009f]/g, '\ufffd') : kit
  if (Array.isArray(kit) && Array.isArray(driver)) return kit.map((held, i) => undefinedBytes(held, driver[i]))
  if (kit === null || typeof kit !== 'object' || Object.getPrototypeOf(kit) !== Object.prototype) return kit
  return Object.fromEntries(Object.entries(kit).map(([key, held]) => [key, undefinedBytes(held, driver?.[key])]))
}
const { runs } = JSON.parse(await readFile(path.join(process.argv[2], 'cases.json'), 'utf8'), revive)
for (const { rows, document, run, sets: given } of runs) {
  const ir = readIr(await readFile(document, 'utf8'))
  const { procedure, runs: recorded } = runsOf(await readFile(rows, 'utf8'))
  const { sets } = recorded.find((other) => other.run === run)
  const { results } = ir.objects.find(({ id }) => id === procedure)
  // A JSON result arrives as the pieces of its text, one a row, and as one empty string or no row when there is no value.
  const driver = results.map(({ encoding }, i) => {
    if (encoding !== 'json') return given[i] ?? []
    const text = (given[i] ?? []).map((row) => Object.values(row)[0]).join('')
    return text === '' ? null : JSON.parse(text)
  })
  const expected = driver.length === 1 ? driver[0] : driver
  assert.deepStrictEqual(undefinedBytes(handedOver(resultsOf(results, sets, 'mssql'), 'mssql').value, expected), expected, `${procedure}, ${run}`)

  // What the kit takes for excluded must never be something the server returned.
  for (const view of ['mssql', 'json']) {
    resultsOf(results, sets, view).forEach((result, i) => {
      const { type, encoding, mayBeAbsent, mayBeMissing } = results[i]
      assert.ok(mayBe(ir, type, encoding === 'json' && (mayBeAbsent || mayBeMissing), result.value), `${procedure}, ${run}: the kit takes results[${i}] for excluded`)
    })
  }
}
console.log(`${runs.length} runs`)
