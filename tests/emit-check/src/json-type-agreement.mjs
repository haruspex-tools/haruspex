// Compares the generated modules' jsonTypeChanges with a reference of one regular expression, over random JSON texts: the evidence that
// skipping each string by its quotes finds the numbers that reading each string as a token finds. The reference is plainer, but can't
// be generated: its repeated group overflows the JavaScript engine's stack on a string of some 10 million characters. Called by
// JsonTypeNumbersTests as `node src/json-type-agreement.mjs <folder> <seed> <count>`, the folder holding module.ts, which exports the
// helper. Writes results.json beside it, { "said": how many texts the helper said something of, "differ": the first texts of a
// different answer }.
import { writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const [folder, seed, count] = process.argv.slice(2)
const { jsonTypeChanges } = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

const reference = (text) => {
  for (const [token, fraction, exponent] of text.matchAll(/"(?:[^"\\]|\\.)*"|-?\d+(?:\.(\d+))?(?:[eE]([+-]?\d+))?/g)) {
    if (exponent === undefined) continue
    const power = Number(exponent)
    if (power < 0 && (fraction ?? '').length - power > 10) return `The json type rounds ${token} to 10 decimal places`
    if (power >= 0 && Math.abs(Number(token)) > 1e28) return `The json type refuses ${token}, past 1e28 (error 1007)`
  }
  return undefined
}

// A linear congruential generator: the same texts on every run of a seed, which Math.random can't give.
let state = Number(seed) >>> 0
const below = (n) => {
  state = (Math.imul(state, 1664525) + 1013904223) >>> 0
  return Math.floor((state / 2 ** 32) * n)
}
const pick = (from) => from[below(from.length)]
const many = (most, make) => Array.from({ length: below(most) }, make)

const pieces = ['"', '\\', '\\"', '\n', '\u0001', '\ud800', '\udc00', ' ', '😀', 'é', 'a', ':', ',', '{', ']', '-1', '.5E9', '1e-11', '1e29']
const string = () => many(8, () => pick(pieces)).join('')
const number = () => pick([0, 5, 0.1, 1.5e-7, 1.2345678901e-7, 1e-11, -1e-11, 5e-324, -1e23, 1e28, 1e29, Number.MAX_VALUE, (below(2 ** 32) / 2 ** 31 - 1) * 10 ** (below(60) - 30)])
const value = (depth) => {
  const kind = below(depth > 3 ? 4 : 7)
  if (kind === 0) return number()
  if (kind === 1) return pick([true, false, null])
  if (kind < 4) return string()
  return kind < 5 ? many(4, () => value(depth + 1)) : Object.fromEntries(many(4, () => [string(), value(depth + 1)]))
}

let said = 0
const differ = []
for (let i = 0; i < Number(count); i++) {
  const text = JSON.stringify(value(0))
  const expected = reference(text)
  const answer = jsonTypeChanges(text)
  if (answer !== undefined) said++
  if (answer !== expected && differ.length < 20) differ.push(`${text}: ${answer}, not ${expected}`)
}
await writeFile(path.join(folder, 'results.json'), JSON.stringify({ said, differ }))
console.log(`${count} texts`)
