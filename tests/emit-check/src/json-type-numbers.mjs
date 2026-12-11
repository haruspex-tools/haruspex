// Runs JSON texts through the generated modules' helper that says which number SQL Server's json type would not keep, and writes what
// it says of each: the evidence that its scanner finds each number outside strings and judges it. Called by JsonTypeNumbersTests as
// `node src/json-type-numbers.mjs <folder>`, the folder holding module.ts, which exports the helper as jsonTypeChanges, and
// cases.json, { "texts": [text] }. Writes results.json beside them: for each text, what the helper says, or null where it says
// nothing.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const { texts } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'))

// The module is TypeScript; Node strips its types (the helper uses only erasable syntax).
const { jsonTypeChanges } = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

await writeFile(path.join(folder, 'results.json'), JSON.stringify(texts.map((text) => jsonTypeChanges(text) ?? null)))
console.log(`${texts.length} texts`)
