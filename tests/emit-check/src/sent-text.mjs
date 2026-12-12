// What a parameter's schema sends: the text a value is turned into before it reaches the server.
//
// Run by ValibotSentTextTests as `node src/sent-text.mjs <folder> <cases.json>`, the folder holding module.ts, a module haruspex
// generated, and the cases a JSON array of { schema, key, value }: the value is checked by the key's own schema in the named
// object schema's entries, through Standard Schema. Prints a JSON array of what each case gives: the sent text, or null when
// the value is refused.
import { readFileSync } from 'node:fs'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

// The generated module is TypeScript; Node strips its types (the module uses only erasable syntax).
const module = await import(pathToFileURL(path.resolve(process.argv[2], 'module.ts')).href)
const cases = JSON.parse(readFileSync(process.argv[3], 'utf8'))
const sent = cases.map(({ schema, key, value }) => {
  const result = module[schema].entries[key]['~standard'].validate(value)
  return result.issues === undefined ? result.value : null
})
console.log(JSON.stringify(sent))
