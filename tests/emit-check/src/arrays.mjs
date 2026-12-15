// An array is no object to a generated module: what ValibotArrayTests.Document's modules (generated/arrays.*) decide of arrays and of
// objects, the same in both libraries, and what the functions over them send (decision 0215). Driven by EmitCheckTests.
import assert from 'node:assert/strict'
import { register } from 'node:module'
import vm from 'node:vm'

register('./ts-resolve.mjs', import.meta.url)

const bare = (entries) => Object.assign(Object.create(null), entries)
const cases = {
  Loose: [[{}, { qty: 1 }, { other: [] }, bare({ qty: 1 })], [[], [{}], [{ qty: 500 }]]],
  Spare: [[{}, { note: 1 }], [[], [1]]],
  Bare: [[{}], [[], [1]]],
  Sized: [[{ length: 2 }], [[], [1, 2]]],
  First: [[{ 0: 1 }], [[1], [1, 2]]],
  Member: [[{ values: 1, toString: 1 }], [[], [1]]],
  Plain: [[{ id: 1 }], [[], [1]]],
  Padded: [[{ '00': 1 }], [[], [1]]],
  Both: [[{ length: 1, width: 1 }], [[1]]],
  Cased: [[{ Length: 1 }], [[1]]],
  // A plain object is one whatever realm made it, and one that has a key named constructor too.
  Counts: [[{}, { a: 1 }, bare({ a: 1 }), vm.runInNewContext('({ a: 1 })'), { constructor: 1 }], [[], [1], new Date(0), new Map(), new (class Counts {})(), null, 1]],
  Anything: [[{}, [], [{}], bare({ a: [1] }), vm.runInNewContext('({ a: [1] })')], [new Date(0), new Map()]],
}

/** What a function binds, or the name of the error it throws, over a double that returns nothing. */
const sent = async (fn, params) => {
  const bound = []
  const bind = (_, __, value) => void bound.push(value)
  const db = { request: () => ({ input: bind, output: bind, execute: async () => ({ recordsets: [], output: {}, returnValue: 0 }) }) }
  try {
    await fn(db, params)
    return bound
  } catch (error) {
    return error.name
  }
}

for (const library of ['zod', 'valibot']) {
  const schemas = await import(`../generated/arrays.${library}.ts`)
  const validate = (name, value) => schemas[`Get${name}Schema`]['~standard'].validate(value)
  for (const [name, [taken, refused]] of Object.entries(cases)) {
    for (const value of taken) assert.equal(validate(name, value).issues, undefined, `${library} ${name} refuses ${JSON.stringify(value)}`)
    for (const value of refused) assert.ok(validate(name, value).issues, `${library} ${name} takes ${JSON.stringify(value)}`)
  }

  // A union tries its later variants after one refuses the array.
  assert.deepEqual(validate('Nested', [1, 2]).value, [1, 2])
  assert.deepEqual(validate('Nested', { id: 1 }).value, { id: 1 })

  const { addLines, addCounts } = await import(`../generated/arrays.${library === 'zod' ? 'mssql' : 'valibot-mssql'}.ts`)
  const refused = 'HaruspexParameterError'
  assert.deepEqual(await sent(addLines, { lines: [{ qty: 5 }] }), ['[{"qty":5}]'])
  assert.deepEqual(await sent(addLines, { lines: { qty: 5 } }), ['{"qty":5}'])
  assert.deepEqual(await sent(addLines, { lines: [] }), ['[]'])
  // Its type allows this call (arrays-usage.ts). The list fails on 500, and was then sent as the object {"0":{"qty":500}}.
  assert.equal(await sent(addLines, { lines: [{ qty: 500 }] }), refused)
  assert.deepEqual(await sent(addCounts, { counts: { a: 1 } }), ['{"a":1}'])
  assert.equal(await sent(addCounts, { counts: [1] }), refused)
}
