// Runs doubles through a generated module's parameters schemas, each of one parameter declared to hold JSON with a bounded
// or whole number, and writes what each decides and the text it would send: the evidence that the generated check of a declared bound
// gives the declaration's own verdict on the text JSON.stringify writes. Called by DeclaredBoundsAgreementTests as
// `node src/declared-bounds.mjs <folder>`, the folder holding module.ts, a generated Zod or Valibot module, and cases.json,
// { "schemas": [{ "schema", "key", "form" }], "values": [hex] }: each schema an export of the module, the parameter's key, and
// whether the number is sent as { "v": number } ("object") or [number] ("array"); each value a double's 64 bits in hexadecimal,
// so that no digit is lost on the way. Writes verdicts.json beside them: for each schema, for each value, [accepted, text],
// text being what the schema sends when it accepts and what JSON.stringify writes of the value when it refuses.
import { readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const folder = process.argv[2]
const { schemas, values } = JSON.parse(await readFile(path.join(folder, 'cases.json'), 'utf8'))

// The generated module is TypeScript; Node strips its types (the module uses only erasable syntax).
const module = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

const view = new DataView(new ArrayBuffer(8))
const doubles = values.map((hex) => {
  view.setBigUint64(0, BigInt(`0x${hex}`))
  return view.getFloat64(0)
})

const verdicts = schemas.map(({ schema, key, form }) =>
  doubles.map((x) => {
    const sent = form === 'object' ? { v: x } : [x]
    // Through Standard Schema, which both libraries implement and the generated functions call.
    const result = module[schema]['~standard'].validate({ [key]: sent })
    return result.issues === undefined ? [true, result.value[key]] : [false, JSON.stringify(sent)]
  }),
)

await writeFile(path.join(folder, 'verdicts.json'), JSON.stringify(verdicts))
console.log(`${schemas.length} schemas, ${doubles.length} values each`)
