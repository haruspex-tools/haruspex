// Passes values to a generated module's parameters schemas, whose json parameter's JSON the schema writes, and writes what each schema
// says. Called by WrittenJsonSchemas as `node src/written-json.mjs <folder>`, the folder holding module.ts and cases.json,
// { "cases": [{ "schema": "<exported schema>", "value": "<JavaScript>" }] }: each value an expression, since many a test needs (one of 129
// levels, one with a toJSON, a lone surrogate) JSON can't hold or can't hold briefly. In an expression, nested(n, inner) is n arrays
// round inner, or n empty ones. Writes results.json beside them: for each case, the messages of the issues found, none where the schema
// accepts the value. A schema that throws is an error here, not a verdict: Zod's Standard Schema answers a throw with a promise that
// rejects, so each result is awaited.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const { cases } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'))
const module = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

const nested = (levels, inner) => {
  let value = inner
  for (let i = 0; i < levels; i++) value = value === undefined ? [] : [value]
  return value
}

const results = []
for (const { schema, value } of cases) {
  const j = new Function('nested', `return (${value})`)(nested)
  const result = await module[schema]['~standard'].validate({ j })
  results.push((result.issues ?? []).map((issue) => issue.message))
}
await writeFile(path.join(folder, 'results.json'), JSON.stringify(results))
console.log(`${cases.length} values`)
