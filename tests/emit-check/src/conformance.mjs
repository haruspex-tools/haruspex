// Runs the IR package's conformance kit over haruspex's own Zod, Valibot or JSON Schema: `node src/conformance.mjs <folder> <library>`
// (ConformanceKitTests). The folder is empty and inside this npm package, so that the modules written there find the library. The
// kit is staged as npm would pack it, and what it loads for each document is the snapshot committed beside that IR.
//
// The backend as it is must pass, with every value it can't refuse named here. Then each fault is planted in it, and the kit must
// report that fault: a kit that passes anything would pass the first. The JSON Schema goes through Ajv in the kit's other view, as text.
import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import Ajv2020 from 'ajv/dist/2020.js'
import addFormats from 'ajv-formats'
import { stageIr } from '../../../packaging/npm/packages.mjs'

const [folder, library] = [path.resolve(process.argv[2]), process.argv[3]]
const fixtures = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', 'fixtures')
const extension = { zod: 'ts', valibot: 'ts', jsonschema: 'json' }[library]
const snapshots = new Map(
  fs.readdirSync(fixtures).flatMap((fixture) => {
    const expected = path.join(fixtures, fixture, 'expected')
    const suffix = `.${library}.verified.${extension}`
    if (!fs.existsSync(expected)) return []
    return fs.readdirSync(expected).filter((file) => file.endsWith(suffix)).map((file) => [file.slice(0, -suffix.length), path.join(expected, file)])
  }),
)

stageIr(path.join(folder, 'package'), '0.0.0')
const { conformance } = await import(pathToFileURL(path.join(folder, 'package', 'conformance.mjs')).href)

const load = async (document) => {
  const [{ id, name }] = document.objects
  if (library === 'jsonschema') {
    // Without allErrors, Ajv 8.20 never misses a required key named "": it tests the missing key's name for being truthy.
    const ajv = new Ajv2020({ strict: true, allErrors: true })
    addFormats(ajv)
    ajv.addSchema(JSON.parse(fs.readFileSync(snapshots.get(id), 'utf8')), 'document')
    const validate = ajv.getSchema(`document#/$defs/${name}`)
    return {
      check: (_, text) => {
        const value = JSON.parse(text)
        return validate(value) ? { value } : { issues: validate.errors.map(({ message, instancePath }) => ({ message: `${instancePath}: ${message}` })) }
      },
    }
  }
  const file = path.join(folder, `${id}.${library}.ts`)
  if (!fs.existsSync(file)) fs.copyFileSync(snapshots.get(id), file)
  const schemas = await import(pathToFileURL(file).href)
  return { check: (_, value) => schemas[`${name}Schema`]['~standard'].validate(value) }
}
const run = (options = {}) => conformance({ view: library === 'jsonschema' ? 'json' : 'mssql', load, print: () => {}, ...options })

// What the library can't be made to refuse as the emitter writes it, place by place, so that nothing joins the list unseen.
const array = "Valibot's object takes a list for an object, and the union's object has no key that the list would lack."
const known = {
  zod: {},
  jsonschema: {},
  valibot: {
    'desk.job_card results[0].parts_or_none[] never-null': array,
    'desk.job_card results[0].parts_or_none[].part never-null': array,
    'desk.job_card results[0].parts_or_none[].part always-present': array,
  },
}[library]
const inText = 'A JSON Schema says nothing that is checked of what a string holds.'
const cannotRefuse = ({ object, path, claim, inJsonText }) =>
  library === 'jsonschema' && inJsonText ? inText : known[`${object} ${path} ${claim}`]
const right = await run({ cannotRefuse })
console.log(right.text)
assert.match(right.text, /\nNot checked: .*a bound, a length, a number of digits or items, a value set or a type\.$/)
assert.ok(right.passed)
assert.deepEqual(right.notRefused.filter(({ reason }) => reason !== inText).map(({ object, path, claim }) => `${object} ${path} ${claim}`).sort(), Object.keys(known).sort())

// In the view as text every digit counts: a check that keeps them all is right, and one that keeps a digit too few isn't. A whole
// number may come back as a bigint, or as its text.
if (library === 'jsonschema') {
  const reading = (number) => async (document) => {
    const { check } = await load(document)
    return {
      check: (id, text) => {
        const answer = check(id, text)
        return answer.issues ? answer : { value: JSON.parse(text, (_, held, { source }) => (typeof held === 'number' && /^-?\d+$/.test(source) ? number(source) : held)) }
      },
    }
  }
  for (const number of [BigInt, String]) assert.ok((await run({ cannotRefuse, load: reading(number) })).passed, `the kit refused whole numbers kept with ${number.name}`)
  for (const number of [(text) => BigInt(Number(text)), (text) => String(Number(text))]) {
    const rounded = await run({ cannotRefuse, load: reading(number) })
    assert.ok(!rounded.passed, 'the kit passed a whole number rounded')
    assert.match(rounded.text, /is 9223372036854775807, and came back as "?922337203685477\d+/)
  }
  console.log('whole numbers held to their digits')
  process.exit(0)
}

// The faults below change a value the library gives back, so they are planted where values aren't text.

/** The backend with its check changed. */
const faulty = (change) => async (document) => {
  const { check } = await load(document)
  return { check: (id, value) => change(check, id, value) }
}
/** The value with `change` made of everything in it that it changes, the innermost first. */
const everywhere = (value, change) => {
  const held = Array.isArray(value)
    ? value.map((item) => everywhere(item, change))
    : value !== null && typeof value === 'object' && Object.getPrototypeOf(value) === Object.prototype
      ? Object.fromEntries(Object.entries(value).map(([key, item]) => [key, everywhere(item, change)]))
      : value
  return change(held)
}
const isRow = (value) => value !== null && typeof value === 'object' && Object.getPrototypeOf(value) === Object.prototype
const holdsNull = (value) => value === null || (Array.isArray(value) ? value.some(holdsNull) : isRow(value) && Object.values(value).some(holdsNull))
const accepted = (value) => ({ value })
/** The backend with `change` made of everything in what it hands back. */
const handingBack = (change) => faulty((check, id, value) => {
  const answer = check(id, value)
  return answer.issues ? answer : accepted(everywhere(answer.value, change))
})
/** The backend with `change` made in place, of each list and row it was given, before it hands that same value back. */
const changing = (change) => faulty((check, id, value) => {
  const answer = check(id, value)
  if (answer.issues) return answer
  const within = (held) => {
    if (!Array.isArray(held) && !isRow(held)) return
    Object.values(held).forEach(within)
    change(held)
  }
  within(value)
  return accepted(value)
})

// Each fault, with what the kit must say of it.
const faults = [
  ['it accepts anything', { load: faulty((_, __, value) => accepted(value)) }, /accepted a null where the IR says never null/, /accepted no key where/, /Not one of \d+ values the IR excludes was refused/],
  ['it refuses a null that may be there', { load: faulty((check, id, value) => (holdsNull(value) ? { issues: [{ message: 'a null' }] } : check(id, value))) }, /run ".+": refused what SQL Server returned:\n.*a null/],
  ['it names the place and the value it refused', { load: faulty((check, id, value) => (Array.isArray(value) && isRow(value[0]) ? { issues: [{ message: 'no', path: [0, Object.keys(value[0])[0]] }] } : check(id, value))) }, /\[0\]\.\w+: no \(got .+\)/],
  ['it accepts a null for anything', { load: faulty((check, id, value) => (holdsNull(value) ? accepted(value) : check(id, value))) }, /accepted a null where the IR says never null/],
  ['it accepts a row without its keys', { load: faulty((check, id, value) => {
    const answer = check(id, value)
    return answer.issues?.every((issue) => /undefined|Invalid key/.test(issue.message)) ? accepted(value) : answer
  }) }, /accepted no key where the IR says the key is always there/],
  ['it drops a key', { load: faulty((check, id, value) => {
    const answer = check(id, value)
    return answer.issues ? answer : accepted(everywhere(answer.value, (held) => (isRow(held) ? Object.fromEntries(Object.entries(held).slice(1)) : held)))
  }) }, /handed back something else:\n\s+the key \S+ was dropped/],
  ['it drops a row', { load: faulty((check, id, value) => {
    const answer = check(id, value)
    return answer.issues || !Array.isArray(answer.value) ? answer : accepted(answer.value.slice(1))
  }) }, /holds \d+ items, and came back with \d+/],
  ['it reads a bigint as a number', { load: faulty((check, id, value) => {
    const answer = check(id, value)
    return answer.issues ? answer : accepted(everywhere(answer.value, (held) => (typeof held === 'string' && /^-?\d{16,19}$/.test(held) ? Number(held) : held)))
  }) }, /is "-?\d+", and came back as -?\d+/],
  ['it drops null keys from the value it was given', { load: changing((held) => {
    if (isRow(held)) for (const [key, item] of Object.entries(held)) if (item === null) delete held[key]
  }) }, /the key \S+ was dropped/],
  ['it empties the lists it was given', { load: changing((held) => {
    if (Array.isArray(held)) held.length = 0
  }) }, /holds \d+ items, and came back with 0/],
  ['it makes a null a value', { load: handingBack((held) => (held === null ? 0 : held)) }, /is null, and came back as 0/],
  ['it turns booleans round', { load: handingBack((held) => (typeof held === 'boolean' ? !held : held)) }, /is true, and came back as false/],
  ['it gives every date as one', { load: handingBack((held) => (held instanceof Date ? new Date(0) : held)) }, /is "\S+", and came back as "1970-01-01T00:00:00.000Z"/],
  ['it empties bytes', { load: handingBack((held) => (held instanceof Uint8Array ? held.subarray(0, 0) : held)) }, /came back with other bytes/],
  ['it writes every number as one text', { load: handingBack((held) => (typeof held === 'number' ? '-7' : held)) }, /is \d+, and came back as "-7"/],
  ["it misses a key of a union's later variant", { load: faulty((check, id, value) => {
    const rows = id === 'flow.sales_by_mode' && Array.isArray(value?.[0]) ? value[0] : []
    return rows.some((row) => isRow(row) && 'code' in row && !('region_id' in row)) ? accepted(value) : check(id, value)
  }) }, /flow\.sales_by_mode \S+region_id: accepted no key/],
  ['it hands back nothing', { load: faulty((check, id, value) => (check(id, value).issues ? check(id, value) : {})) }, /answered with no value/],
  ['it answers yes', { load: faulty(() => true) }, /check answered true, which is not/],
  ['it throws its refusal', { load: faulty((check, id, value) => {
    const answer = check(id, value)
    if (answer.issues) throw new Error('refused')
    return answer
  }) }, /check threw: Error: refused/],
  ['its Promise accepts anything', { load: faulty(async (_, __, value) => accepted(value)) }, /Not one of \d+ values/],
  ['its Promise is rejected', { load: faulty(async () => Promise.reject(new Error('late'))) }, /check threw: Error: late/],
  ['it gives no check', { load: () => ({}) }, /load failed: TypeError: load gave no check function/],
  ['it is run over nothing', { only: () => false }, /No run was checked/],
]
for (const [fault, options, ...reports] of faults) {
  const report = await run(options)
  assert.ok(!report.passed, `the kit passed a backend though ${fault}`)
  for (const said of reports) assert.match(report.text, said, fault)
}

// A right check that answers with a Promise is waited for, and gives the same report.
assert.equal((await run({ load: faulty(async (check, id, value) => check(id, value)), cannotRefuse })).text, right.text)

// A reason for what isn't refused is printed with every place it was given for, and lets nothing else by.
const excused = await run({ load: faulty((_, __, value) => accepted(value)), cannotRefuse: ({ claim }) => (claim === 'never-null' ? 'It has no nulls.' : undefined) })
assert.ok(!excused.passed)
assert.ok(excused.notRefused.length > 100 && excused.notRefused.every(({ claim }) => claim === 'never-null'))
assert.equal(excused.text.split('\n').filter((line) => line.endsWith(': never-null')).length, excused.notRefused.length)
assert.match(excused.text, /It has no nulls\. \(\d+\)/)
assert.ok(excused.failures.some((failure) => /accepted no key/.test(failure)))
console.log(`${faults.length} faults, each reported`)
