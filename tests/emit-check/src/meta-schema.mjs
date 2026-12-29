// Checks generated JSON Schema documents against the draft 2020-12 meta-schema, and that each compiles under Ajv's strict mode,
// which refuses a keyword it doesn't know, a format no plugin asserts and a pattern that isn't a valid regular expression with
// the u flag. Ajv compiles a definition only when it is asked for or referred to, and a generated document's root refers to none,
// so each is asked for by name. Each document is read alone: that a split module's documents refer to each other rightly is
// split-schema.mjs's to check. Called by JsonSchemaMetaSchemaTests with the folder it wrote the documents to, and by ReportFormatTests,
// IrJsonSchemaTests and ConfigSchemaTests with one document (documents.mjs); exit code 1 when any fails.
import { readFile } from 'node:fs/promises'
import Ajv2020 from 'ajv/dist/2020.js'
import addFormats from 'ajv-formats'
import { documents } from './documents.mjs'

const files = await documents(process.argv.slice(2))
let failed = 0
for (const file of files) {
  const ajv = new Ajv2020({ strict: true, allErrors: true })
  addFormats(ajv)
  const schema = JSON.parse(await readFile(file, 'utf8'))
  const faults = []
  try {
    if (!ajv.validateSchema(schema)) {
      faults.push(`${file}: not a valid 2020-12 schema: ${ajv.errorsText()}`)
    } else {
      ajv.addSchema(schema, 'document')
      const places = ['', ...Object.keys(schema.$defs ?? {}).map((name) => `#/$defs/${encodeURIComponent(name.replaceAll('~', '~0').replaceAll('/', '~1'))}`)]
      for (const place of places) {
        try {
          if (ajv.getSchema(`document${place}`) === undefined) faults.push(`${file}${place}: not found`)
        } catch (error) {
          faults.push(`${file}${place}: ${error.message}`)
        }
      }
    }
  } catch (error) {
    faults.push(`${file}: ${error.message}`)
  }

  if (faults.length > 0) {
    failed++
    console.log(faults.join('\n'))
  }
}

console.log(`${files.length} document(s), ${failed} failed`)
process.exit(failed === 0 ? 0 : 1)
