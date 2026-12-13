// Parses JSON texts with a generated module's schemas and writes what each says: the evidence that a json parameter's and column's
// check refuses what SQL Server does, and nothing the server takes. Called by JsonTextSchemas as `node src/json-texts.mjs <folder>`, the
// folder holding module.ts and cases.json, { "schema": "<exported schema>", "column": true or false, "texts": [text] }, each text its
// UTF-16 code units in base64, since JSON text may hold a lone surrogate, which a JSON file written by .NET can't. Writes results.json
// beside them: for each text, the first issue's message, or null where the schema accepts it. A text is the parameter j, or with "column" the
// column j of one row of the parameter rows. With "engineFails", JSON.parse throws the RangeError an engine throws on text past a limit of
// its own, which no text of a size to test with reaches. The schema is called through Standard Schema, which Zod and Valibot both implement.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const { schema, column, engineFails, texts } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'))
const { [schema]: schemaOf } = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

const parse = JSON.parse
if (engineFails)
  JSON.parse = () => {
    throw new RangeError('Too large for this engine')
  }
const results = texts.map((units) => {
  const j = Buffer.from(units, 'base64').toString('utf16le')
  const result = schemaOf['~standard'].validate(column ? { rows: [{ j }] } : { j })
  return result.issues?.[0].message ?? null
})
JSON.parse = parse
await writeFile(path.join(folder, 'results.json'), JSON.stringify(results))
console.log(`${texts.length} texts`)
