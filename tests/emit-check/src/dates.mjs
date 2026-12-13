// Runs the function generated for the module EmitCheckTests.Dates writes (generated/dates.mssql.ts and dates.valibot-mssql.ts) against a
// double that keeps what each call binds, and checks what a date or time OUTPUT parameter is sent as (decision 0207): a Date whose
// local fields are its UTC ones, which the driver reads by the pool's useUTC. What the server makes of it is the differential tests'
// (OutputParameterTests). Driven by EmitCheckTests, which sets TZ to a zone that isn't UTC.
import assert from 'node:assert/strict'
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises'
import { register } from 'node:module'

register('./ts-resolve.mjs', import.meta.url)

const nothing = { day: null, clock: null, slot: null, logged: null, opened: null, stamped: null, since: null }
const { since: _, ...back } = nothing

assert.notEqual(new Date(2026, 10, 16).getTimezoneOffset(), 0, 'the zone must not be UTC')

/** The clock time a Date's fields give, as the driver reads them with useUTC on, and off. */
const utc = (d) => [d.getUTCFullYear(), d.getUTCMonth() + 1, d.getUTCDate(), d.getUTCHours(), d.getUTCMinutes(), d.getUTCSeconds(), d.getUTCMilliseconds()]
const local = (d) => [d.getFullYear(), d.getMonth() + 1, d.getDate(), d.getHours(), d.getMinutes(), d.getSeconds(), d.getMilliseconds()]

// With schemas that take anything, as an application's own might: a day or an offset there is none of is sent as an invalid Date, which
// the driver refuses, where JavaScript would read 30 February as 2 March.
const open = new URL(`../accept/dates-${process.pid}/`, import.meta.url)
await mkdir(open, { recursive: true })
try {
  const functions = await readFile(new URL('../generated/dates.mssql.ts', import.meta.url), 'utf8')
  await writeFile(new URL('dates.mssql.ts', open), functions.replace("} from './dates.zod.js'", "} from './open.mjs'"))
  const any = "{ '~standard': { validate: (value) => ({ value }) } }"
  await writeFile(new URL('open.mjs', open), ['ShiftSchema', 'ShiftParamsSchema', 'ShiftOutputSchema'].map((name) => `export const ${name} = ${any}\n`).join(''))
  const { shift } = await import(new URL('dates.mssql.ts', open).href)
  for (const [value, valid] of [
    ['2026-11-16T08:30:00', true],
    ['2026-02-30T08:30:00', false],
    ['2026-11-16T24:00:00', false],
    ['2026-11-16T08:30:00+14:00', true],
    ['2026-11-16T08:30:00+14:01', false],
    ['2026-11-16T08:30:00-23:00', false],
    ['16 Nov 2026', false],
    ['', false],
    ['T', false],
  ]) {
    let sent
    const bind = (name, type, held) => void (name === 'opened' && (sent = held))
    await shift({ request: () => ({ input: bind, output: bind, execute: async () => ({ recordsets: [[{ n: 1 }]], output: back, returnValue: 0 }) }) }, { ...nothing, opened: value })
    assert.equal(!Number.isNaN(sent.getTime()), valid, `with any schema: '${value}'`)
  }
} finally {
  await rm(open, { recursive: true })
}

for (const library of ['mssql', 'valibot-mssql']) {
  const { shift } = await import(`../generated/dates.${library}.ts`)
  const bound = async (params, output = {}) => {
    const sent = {}
    const bind = (name, type, value) => void (sent[name] = [type, value])
    const db = { request: () => ({ input: bind, output: bind, execute: async () => ({ recordsets: [[{ n: 1 }]], output: { ...back, ...output }, returnValue: 0 }) }) }
    const returned = await shift(db, { ...nothing, ...params })
    return { sent, returned }
  }

  // The fields sent, the ten-millionths of a second past the millisecond, and the minutes east of UTC.
  for (const [key, value, fields, past = 0, east = 0] of [
    ['day', '2026-11-16', [2026, 11, 16, 0, 0, 0, 0]],
    ['day', '0001-01-01', [1, 1, 1, 0, 0, 0, 0]],
    ['day', '9999-12-31', [9999, 12, 31, 0, 0, 0, 0]],
    ['clock', '08:30:15', [1970, 1, 1, 8, 30, 15, 0]],
    ['clock', '23:59:59.9999999', [1970, 1, 1, 23, 59, 59, 999], 9999],
    ['slot', '2026-11-16T08:30:00', [2026, 11, 16, 8, 30, 0, 0]],
    ['logged', '2026-11-16T08:30:00.997', [2026, 11, 16, 8, 30, 0, 997]],
    // An hour New York's clocks skip.
    ['opened', '2026-03-08T02:30:00.1234567', [2026, 3, 8, 2, 30, 0, 123], 4567],
    ['opened', '2026-11-16T08:30:00.1', [2026, 11, 16, 8, 30, 0, 100]],
    ['opened', '2026-11-16T08:30:00.0000001', [2026, 11, 16, 8, 30, 0, 0], 1],
    // The instant goes, and the offset beside it.
    ['stamped', '2026-11-16T08:30:00.1234567+05:30', [2026, 11, 16, 3, 0, 0, 123], 4567, 330],
    ['stamped', '2026-11-16T08:30:00-00:30', [2026, 11, 16, 9, 0, 0, 0], 0, -30],
    ['stamped', '2026-11-16T08:30:00Z', [2026, 11, 16, 8, 30, 0, 0]],
    ['stamped', '2026-11-16T08:30:00-14:00', [2026, 11, 16, 22, 30, 0, 0], 0, -840],
    ['until', '2026-11-16T08:30:00', [2026, 11, 16, 8, 30, 0, 0]],
  ]) {
    const date = (await bound({ [key]: value })).sent[key][1]
    assert.ok(date instanceof Date, `${library}: ${key} ${value}`)
    assert.deepEqual([utc(date), local(date)], [fields, fields], `${library}: ${key} ${value}`)
    assert.deepEqual([Math.round(date.nanosecondDelta * 1e7), -date.getTimezoneOffset() + 0], [past, east], `${library}: ${key} ${value}`)
  }

  // NULL and a parameter left out, which are no date; an input one, as its text; and one with a default, bound only when given.
  const { sent } = await bound({ day: undefined, since: '2026-11-16T08:30:00' })
  assert.deepEqual([sent.day[1], sent.opened[1], sent.since[1], 'until' in sent], [null, null, '2026-11-16T08:30:00', false])

  // What comes back is the driver's Date itself, with the digits it keeps beside the time, and no key for one left out.
  const date = Object.assign(new Date('2026-11-17T08:30:00.123Z'), { nanosecondsDelta: 0.0004567 })
  const { returned } = await bound({}, { opened: date })
  assert.equal(returned.output.opened, date)
  assert.deepEqual(Object.keys(returned.output), Object.keys(back))

  // Text, as a double written for another version may give, is refused as a wrong result, not read as a date.
  await assert.rejects(bound({}, { opened: '2026-11-17 08:30:00' }), { name: 'HaruspexResultError', part: 'the OUTPUT parameters' })
}
