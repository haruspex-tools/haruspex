// Runs values through a generated module's schemas, or a generated JSON Schema document's definitions, and compares what each
// decides with what a test expects: the evidence that a schema refuses the forms SQL Server and the mssql driver never hand
// over, as well as accepting the ones they do. Called by ZodVerdictTests and ValibotVerdictTests as
// `node src/schema-verdicts.mjs <folder>`, the folder holding cases.json, [{ "schema" or "definition", "value", "accepted" }], and
// what the cases name: module.ts, a generated Zod or Valibot module, for a "schema" (an export of it, run through Standard
// Schema's validate, which both implement and the generated functions call); document.json, a generated JSON Schema document, for a "definition" (one of its
// $defs), validated by Ajv as accept-json-schema.mjs validates one (strict, draft 2020-12, formats asserted). Each value is as a
// caller would hand it over. A case with "kept" is also given back unchanged, so that a union's variant that drops a key the value has
// is seen. Exit code 1 when anything decides other than expected.
import { existsSync } from 'node:fs'
import { readFile } from 'node:fs/promises'
import path from 'node:path'
import { isDeepStrictEqual } from 'node:util'
import { pathToFileURL } from 'node:url'
import Ajv2020 from 'ajv/dist/2020.js'
import addFormats from 'ajv-formats'

const folder = process.argv[2]
// A number JSON can't hold, an infinity or NaN, is written { "$number": "Infinity" }.
const revive = (_, value) =>
  value !== null && typeof value === 'object' && Object.keys(value).length === 1 && '$number' in value ? Number(value.$number) : value
const cases = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'), revive)

// The generated module is TypeScript; Node strips its types (the module uses only erasable syntax).
const moduleFile = path.join(folder, 'module.ts')
const schemas = existsSync(moduleFile) ? await import(pathToFileURL(moduleFile).href) : {}

const ajv = new Ajv2020({ strict: true, allErrors: true })
addFormats(ajv)
const documentFile = path.join(folder, 'document.json')
if (existsSync(documentFile)) ajv.addSchema(JSON.parse(await readFile(documentFile, 'utf8')), 'document.json')

const decides = ({ schema, definition, value }) =>
  schema !== undefined ? schemas[schema]['~standard'].validate(value).issues === undefined : ajv.getSchema(`document.json#/$defs/${definition}`)(value)

const keeps = ({ schema, value, kept }) => !kept || isDeepStrictEqual(schemas[schema]['~standard'].validate(value).value, value)

const changed = cases.filter((c) => c.accepted && decides(c) && !keeps(c))
for (const { schema, value } of changed)
  console.log(`${schema}: ${JSON.stringify(value)} was given back as ${JSON.stringify(schemas[schema]['~standard'].validate(value).value)}`)
const wrong = cases.filter((c) => decides(c) !== c.accepted)
for (const { schema, definition, value, accepted } of wrong)
  console.log(`${schema ?? definition}: ${JSON.stringify(value)} was ${accepted ? 'refused' : 'accepted'}`)
console.log(`${cases.length} values checked, ${wrong.length} decided wrongly, ${changed.length} changed`)
process.exit(wrong.length + changed.length === 0 ? 0 : 1)
