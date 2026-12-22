// Runs real output through the generated Zod or Valibot: the differential tests' acceptance checks
// (Haruspex.DifferentialTests/ZodAcceptanceTests.cs, ValibotAcceptanceTests.cs) write a folder holding a fixture's generated
// module and cases.json, the output of every run of the fixture, and call this with the folder. Each schema is run through
// Standard Schema's validate, which both libraries implement and the generated functions call. Exit code 1 when any schema
// rejects its run's output.
//
// cases.json is { "module": "<file>.zod.ts", "strictModule": "<file>.zod.ts", "cases": [{ "run", "schema", "value" }] },
// strictModule optional. A value is what a caller
// would hand the schema: a FOR JSON result's text exactly as SQL Server wrote it (so JSON.parse rounds its numbers
// as it would in an application), null for an absent one (the IR's reader convention), and rows as the
// mssql driver delivers them, with dates as { "$date": "…" } turned into Date objects here, and binary values as
// { "$bytes": "<base64>" } into Buffers.
//
// A schema must also keep every key of the output: z.object and v.object strip the keys they don't know, and every key SQL Server
// writes is one the IR knows, so a dropped key means the parse took the wrong variant of a union (a row of a superset
// read by a subset), which would hide a column from the application without an error.
//
// That check can't see inside JSON text, whose content a refinement parses and throws away, so a key the schema names wrongly
// there, left out when null, would pass. strictModule, the same IR emitted with ZodObjects.Strict (ValibotObjects.Strict), closes every object: it
// accepts only what the default module does and refuses a key it doesn't list, wherever it is.
import { readFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const revive = (_, value) =>
  value !== null && typeof value === 'object' && !Array.isArray(value) && Object.keys(value).length === 1
    ? '$date' in value
      ? new Date(value.$date)
      : '$bytes' in value
        ? Buffer.from(value.$bytes, 'base64')
        : value
    : value
const { module, strictModule, cases } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'), revive)
// The generated module is TypeScript; Node strips its types (the module uses only erasable syntax).
const load = (file) => import(pathToFileURL(path.resolve(folder, file)).href)
const modules = [{ label: '', schemas: await load(module) }]
if (strictModule !== undefined)
  modules.push({ label: ' (strict)', schemas: await load(strictModule) })

// The paths of keys in `input` that `output` lacks, at any depth. Every object inherits a constructor, so only an own key counts. Dates and other class instances are values, not objects.
const dropped = (input, output, at) => {
  if (Array.isArray(input))
    return Array.isArray(output) ? input.flatMap((item, i) => dropped(item, output[i], `${at}[${i}]`)) : []
  if (input === null || typeof input !== 'object' || Object.getPrototypeOf(input) !== Object.prototype)
    return []
  if (output === null || typeof output !== 'object')
    return []
  return Object.keys(input).flatMap((key) => (Object.hasOwn(output, key) ? dropped(input[key], output[key], `${at}.${key}`) : [`${at}.${key}`]))
}

let rejected = 0
for (const { run, schema, value } of cases) {
  for (const { label, schemas } of modules) {
    const result = schemas[schema]['~standard'].validate(value)
    const success = result.issues === undefined
    const lost = success ? dropped(value, result.value, '') : []
    if (lost.length > 0) {
      rejected++
      console.log(`${run}: ${schema}${label} accepted the output but dropped ${lost.slice(0, 10).join(', ')}`)
    } else if (!success) {
      rejected++
      console.log(`${run}: ${schema}${label} rejected the output:`)
      for (const issue of result.issues.slice(0, 10)) {
        // A path's segment is a key or, in Valibot's, { key }. Zod 4 leaves the value out of an issue unless asked, so it is
        // looked up by the issue's path.
        const keys = (issue.path ?? []).map((segment) => (typeof segment === 'object' ? segment.key : segment))
        const got = keys.reduce((v, key) => (v == null ? v : v[key]), value)
        console.log(`  ${keys.join('.')}: ${issue.message} (got ${JSON.stringify(got)})`)
      }
    }
  }
}

console.log(`${cases.length} run(s), ${rejected} rejected`)
process.exit(rejected === 0 ? 0 : 1)
