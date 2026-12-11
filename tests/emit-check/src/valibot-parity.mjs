// Runs strings through a generated Zod module's schemas and a generated Valibot module's schemas of the same names, and prints
// each value on which the two decide differently: the evidence that the patterns the Valibot emitter writes in place of Zod's
// checks of GUIDs, dates and times (Valibot's own refuse forms Zod accepts) give Zod's verdicts. Called by ValibotParityTests as
// `node src/valibot-parity.mjs <folder>`, the folder holding zod.ts, valibot.ts and cases.json,
// { "schemas": [{ "schema", "kind", "key"? }] }, each schema an export of both modules taking { v: string }, or { [key]: { v: string } }
// where it names a key (a parameter's), its kind one of date, time, datetime and guid, which says which strings it is asked about. Writes differences.json beside them: [{ schema, value, zod }], zod being Zod's verdict. Each verdict is
// Standard Schema's, which both implement and the generated functions call.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const { schemas } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'))
const zod = await import(pathToFileURL(path.join(folder, 'zod.ts')).href)
const valibot = await import(pathToFileURL(path.join(folder, 'valibot.ts')).href)

const product = (...lists) => lists.reduce((all, list) => all.flatMap((a) => list.map((b) => a + b)), [''])

// Dates: leap years by each rule, each month's last days and the next, and the forms near the right one.
const years = ['0000', '0001', '0004', '0100', '0400', '1900', '1904', '2000', '2024', '2026', '2100', '2400', '9999']
const months = ['00', '01', '02', '04', '06', '09', '11', '12', '13']
const days = ['00', '01', '09', '28', '29', '30', '31', '32']
const dates = [...product(years, ['-'], months, ['-'], days), '10000-01-01', '2026-1-01', '2026-01-1', '2026/01/01', '20260101', ' 2026-01-01', '2026-01-01 ', '', '2026-01-01T00:00:00', '+2026-01-01', '-2026-01-01', '2026-W01-1', '2026-001']

// Times: each field's edges, no seconds or seconds, fractions of each length, and each kind of suffix.
const fractions = ['', '.', '.0', '.5', '.12', '.123', '.1234', '.12345', '.123456', '.1234567', '.12345678', '.123456789', '.1234567890', ',5']
const clocks = [...product(['00', '09', '23', '24', '9'], [':'], ['00', '59', '60']), ...product(['00', '23', '24'], [':'], ['00', '59'], [':'], ['00', '59', '60', '5'], fractions), '0930', '093000', '09:30:00.5.5', '09h30']
const suffixes = ['', 'Z', 'z', '+01:00', '-01:00', '+00:00', '-23:59', '+23:59', '+24:00', '+01:60', '+0100', '+01', '+1:00', ' Z', 'UTC', '+01:00:00']
const times = [...product(clocks, suffixes), '', ' 09:30:00', '09:30:00 ']

// Date-times: dates that are and aren't, each separator, the times above at fewer dates.
const someDates = ['2024-02-29', '2026-02-29', '2000-02-29', '1900-02-29', '2026-12-31', '2026-13-01', '0000-01-01', '9999-12-31']
const datetimes = [...product(someDates, ['T', 't', ' ', ''], ['09:30', '09:30:00', '09:30:00.5', '23:59:59.9999999', '24:00:00', '09:30:60'], suffixes), '2026-01-01', '2026-01-01T', 'T09:30:00', '']

// GUIDs: every version and variant nibble, each case, and the forms near the canonical one.
const hex = '0123456789abcdefABCDEF'.split('')
const guids = [
  ...product(['6f9619ff-8b86-'], hex, ['011-'], hex, ['42c-00c04fc964ff']),
  '00000000-0000-0000-0000-000000000000', 'ffffffff-ffff-ffff-ffff-ffffffffffff', 'FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF',
  '6F9619FF-8B86-D011-B42D-00C04FC964FF', '{6F9619FF-8B86-D011-B42D-00C04FC964FF}', '6F9619FF8B86D011B42D00C04FC964FF',
  '6F9619FF-8B86-D011-B42D-00C04FC964F', '6F9619FF-8B86-D011-B42D-00C04FC964FFF', '6F9619FG-8B86-D011-B42D-00C04FC964FF',
  ' 6F9619FF-8B86-D011-B42D-00C04FC964FF', '6F9619FF-8B86-D011-B42D-00C04FC964FF ', '6F9619FF_8B86_D011_B42D_00C04FC964FF', '',
]

const values = { date: dates, time: times, datetime: datetimes, guid: guids }
const verdict = (module, { schema, key }, value) =>
  module[schema]['~standard'].validate(key === undefined ? { v: value } : { [key]: { v: value } }).issues === undefined

const differences = []
let checked = 0
for (const c of schemas)
  for (const value of values[c.kind]) {
    checked++
    const z = verdict(zod, c, value)
    if (z !== verdict(valibot, c, value)) differences.push({ schema: c.schema, value, zod: z })
  }

await writeFile(path.join(folder, 'differences.json'), JSON.stringify(differences))
console.log(`${checked} values checked, ${differences.length} decided differently`)
