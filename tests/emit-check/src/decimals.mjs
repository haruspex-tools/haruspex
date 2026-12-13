// Runs the functions generated for the module EmitCheckTests.Decimals writes (generated/decimals.mssql.ts and
// decimals.valibot-mssql.ts) against a double that keeps what each call binds, and checks what a decimal of more than 15 digits and
// a money are sent as, and what is made of the text and bytes an OUTPUT parameter comes back as (decision 0204). What the server
// makes of them is the differential tests' (SentDecimalAgreementTests). Driven by EmitCheckTests.
import assert from 'node:assert/strict'
import { register } from 'node:module'

register('./ts-resolve.mjs', import.meta.url)

/** A connection whose call gives these OUTPUT parameters, and what it was sent: each parameter's type and value, by its name. */
const double = (output = {}) => {
  const sent = {}
  const bind = (name, type, value) => void (sent[name] = [type, value])
  return { sent, db: { request: () => ({ input: bind, output: bind, execute: async () => ({ recordsets: [[{ n: 1 }]], output, returnValue: 0 }) }) } }
}

const bytes = (units) => {
  const buffer = Buffer.alloc(8)
  buffer.writeBigInt64BE(units)
  return buffer
}

const nothing = { rate: null, total: null, tip: null, most: null, price: null, part: null }
const back = { rate: null, total: null, tip: null }

for (const library of ['mssql', 'valibot-mssql']) {
  const { quote, loadRates } = await import(`../generated/decimals.${library}.ts`)
  const bound = async (params) => {
    const { db, sent } = double(back)
    await quote(db, { ...nothing, ...params })
    return sent
  }

  // As text, with the exponent JavaScript writes it with written out: the server refuses one.
  for (const [key, value, text] of [
    ['rate', 0.1, '0.1'],
    ['rate', 1e-7, '0.0000001'],
    ['rate', -1.25e-28, `-0.${'0'.repeat(27)}125`],
    ['rate', 99999999.5, '99999999.5'],
    ['most', 0, '0'],
    ['most', -0, '0'],
    ['most', 1e21, `1${'0'.repeat(21)}`],
    ['most', -1.25e37, `-125${'0'.repeat(35)}`],
    ['price', 7827744917143.57, '7827744917143.57'],
    ['price', null, null],
    ['rate', null, null],
  ]) {
    const [type, sent] = (await bound({ [key]: value }))[key]
    assert.deepEqual([type.length, sent], [41, text], `${library}: ${key} ${String(value)}`)
  }

  // A money OUTPUT parameter as its bytes, from its text: 1.005 * 10000 is 10049.999999999998.
  for (const [value, units] of [[0, 0n], [1.005, 10050n], [-0.0001, -1n], [7827744917143.57, 78277449171435700n], [16490866010707.646, 164908660107076460n], [922337203685477.5, 9223372036854775000n]]) {
    const [type, sent] = (await bound({ total: value })).total
    assert.deepEqual([type.length, sent], [8, bytes(units)], `${library}: total ${String(value)}`)
  }
  assert.equal((await bound({})).total[1], null)

  // An OUTPUT parameter with no default is bound whatever the caller gives, and one left out goes as NULL.
  const unset = await bound({ rate: undefined, total: undefined })
  assert.deepEqual([unset.rate[1], unset.total[1], 'spare' in unset], [null, null, false])

  // Decimals of 15 digits or fewer, smallmoney among them, as numbers, as ever.
  const small = await bound({ part: 1.25, tip: 2.5 })
  assert.deepEqual([small.part[0].precision, small.part[1], small.tip[0].precision, small.tip[1]], [9, 1.25, 10, 2.5])

  // Each row's wide columns as text, its others as they are, and NULL as NULL.
  const { db, sent } = double()
  await loadRates(db, { rates: [{ id: 1, rate: 1e-7, price: 0.5, part: 1.25 }, { id: 2, rate: null, price: null, part: null }] })
  assert.deepEqual([...sent.rates[0].rows], [[1, '0.0000001', '0.5', 1.25], [2, null, null, null]])

  // What an OUTPUT parameter comes back as: text and bytes as their numbers, NULL as null, a plain number, as a double may give, as
  // it is, and a parameter left out of the call as no key at all.
  const held = async (output) => (await quote(double({ ...back, ...output }).db, nothing)).output
  assert.deepEqual(await held({ rate: '0.100000000000000000000000000000', total: bytes(78277449171435700n) }), { ...back, rate: 0.1, total: 7827744917143.57 })
  assert.deepEqual(await held({ rate: `-0.${'0'.repeat(27)}125`, total: bytes(-1n) }), { ...back, rate: -1.25e-28, total: -0.0001 })
  // Divided by 10000 as a double, the count would round twice, to 16490866010707.645.
  assert.equal((await held({ total: bytes(164908660107076460n) })).total, 16490866010707.646)
  assert.deepEqual(await held({}), back)
  assert.deepEqual(await held({ rate: 0.5, total: 12.5, tip: 2.5 }), { rate: 0.5, total: 12.5, tip: 2.5 })
  assert.deepEqual(await held({ spare: '1.5000000000', extra: bytes(15000n) }), { ...back, spare: 1.5, extra: 1.5 })
  assert.deepEqual(await held({ spare: null, extra: null }), { ...back, spare: null, extra: null })

  // Anything else is left for the schema, which refuses it: never read as NaN, 0 or another number.
  for (const output of [{ rate: '' }, { rate: ' ' }, { rate: 'NaN' }, { rate: '0x10' }, { rate: '1e5' }, { rate: '1,5' }, { rate: NaN }, { rate: bytes(1n) }, { total: '1.50' }, { total: Buffer.alloc(7) }, { total: Buffer.alloc(0) }]) {
    await assert.rejects(held(output), { name: 'HaruspexResultError', part: 'the OUTPUT parameters' }, `${library}: ${JSON.stringify(output)}`)
  }
}
