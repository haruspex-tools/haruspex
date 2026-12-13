// Loads each module in the folder it is given, as an application importing it does, so that a schema built from a name the module doesn't define
// fails here: it is built as the module loads. Driven by OutputParameterModulesTests.
import { register } from 'node:module'
import { readdir } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

register('./ts-resolve.mjs', import.meta.url)

const folder = process.argv[2]
const files = (await readdir(folder)).filter((file) => file.endsWith('.ts'))
const failed = []
for (const file of files) await import(pathToFileURL(path.resolve(folder, file)).href).catch((error) => failed.push(`${file}: ${error.name}: ${error.message}`))
if (failed.length > 0) {
  console.error(failed.join('\n'))
  process.exit(1)
}
console.log(`${files.length} modules loaded`)
