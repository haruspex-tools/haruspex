// Runs the functions generated for the module EmitCheckTests.LeftOut writes (generated/left-out.mssql.ts and
// left-out.valibot-mssql.ts) against a double that keeps what each call binds: an OUTPUT parameter the function leaves out is bound by no
// call, and a value for one is refused before a request is made, as a caller without types gives it (decision 0208). What TypeScript
// refuses is left-out-usage.ts's, and what the server does the differential tests' (OutputParameterTests). Driven by EmitCheckTests.
import assert from 'node:assert/strict'
import { register } from 'node:module'

register('./ts-resolve.mjs', import.meta.url)

for (const library of ['mssql', 'valibot-mssql']) {
  const { countKites, listKites, whereNext } = await import(`../generated/left-out.${library}.ts`)

  /** What a call returns and the names it binds, over a double that gives these rows and OUTPUT parameters; requests counts the requests made. */
  const call = async (fn, params, rows, output = {}) => {
    const bound = []
    const bind = (name) => void bound.push(name)
    const seen = { requests: 0, bound }
    const db = { request: () => (seen.requests++, { input: bind, output: bind, execute: async () => ({ recordsets: [rows], output, returnValue: 0 }) }) }
    try {
      seen.value = await fn(db, params)
    } catch (error) {
      seen.error = error
    }
    return seen
  }

  const red = [{ colour: 'red' }]
  for (const params of [{ colour: 'red' }, { colour: 'red', log: undefined }]) {
    const { value, bound } = await call(listKites, params, red)
    assert.deepEqual([value, bound], [red, ['colour']])
  }

  assert.deepEqual((await call(whereNext, undefined, [{ n: 1 }])).bound, [])

  const counted = await call(countKites, { colour: 'red', log: undefined, 'last_seen#': undefined }, red, { n: 3 })
  assert.deepEqual([counted.value, counted.bound], [{ result: red, output: { n: 3 } }, ['colour', 'n']])

  for (const [fn, params, key] of [
    [listKites, { colour: 'red', log: null }, 'log'],
    [listKites, { colour: 'red', log: '<a/>' }, 'log'],
    [countKites, { colour: 'red', log: '{}' }, 'log'],
    [countKites, { colour: 'red', 'last_seen#': 0 }, 'last_seen#'],
    [whereNext, { spot: null }, 'spot'],
    [whereNext, { spot: 'POINT(1 1)' }, 'spot'],
  ]) {
    const { requests, error } = await call(fn, params, red)
    assert.deepEqual([requests, error?.name, error?.kind, error?.issues.map((issue) => issue.path)], [0, 'HaruspexParameterError', 'parameters', [[key]]], `${library} ${key}`)
    assert.match(error.message, new RegExp(`@${key}: Must be left out: `))
  }
}
