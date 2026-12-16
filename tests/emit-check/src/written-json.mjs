// Passes values to a generated module's parameters schemas, whose json parameter's JSON the schema writes, and writes what each schema
// says. Called by WrittenJsonSchemas as `node src/written-json.mjs <folder>`, the folder holding module.ts and cases.json,
// { "cases": [{ "schema": "<exported schema>", "value": "<JavaScript>" }] }: each value an expression, since many a test needs (one of
// 129 levels, one with a toJSON, a lone surrogate) JSON can't hold or can't hold briefly. In an expression, nested(n, inner) is n arrays
// round inner, or n empty ones, and around(set, unset, value) is value, checked with set() called just before and unset() just after
// whatever happens, so that a global a case needs (a BigInt.prototype.toJSON) is there only while that case is checked. Writes
// results.json beside them: for each case, the messages of the issues found, none where the schema accepts the value, and details.json:
// for each case, the issues' messages and paths, and the text the schema sends where it accepts the value. A schema that throws is an
// error here, not a verdict. Zod's Standard Schema runs a check that throws again, asynchronously, and answers with that run's result,
// or a promise that rejects if it throws too (observed, zod 4.6.7), so each result is awaited; a value that throws only once is checked
// twice.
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

const arounds = new WeakSet()
const around = (set, unset, value) => {
  const made = { set, unset, value }
  arounds.add(made)
  return made
}

const results = []
const details = []
for (const { schema, value } of cases) {
  const made = new Function('nested', 'around', `return (${value})`)(nested, around)
  // A WeakSet, not a key read, tells the two apart, so that no getter or proxy a case passes is read here.
  const { set, unset, value: j } =
    typeof made === 'object' && made !== null && arounds.has(made) ? made : { set: () => {}, unset: () => {}, value: made }
  set()
  let result
  try {
    result = await module[schema]['~standard'].validate({ j })
  } finally {
    unset()
  }
  results.push((result.issues ?? []).map((issue) => issue.message))
  details.push({
    messages: (result.issues ?? []).map((issue) => issue.message),
    paths: (result.issues ?? []).map((issue) => (issue.path ?? []).map((key) => String(typeof key === 'object' ? key.key : key)).join('.')),
    sent: result.issues ? null : result.value.j,
  })
}
await writeFile(path.join(folder, 'results.json'), JSON.stringify(results))
await writeFile(path.join(folder, 'details.json'), JSON.stringify(details))
console.log(`${cases.length} values`)
