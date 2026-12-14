// Compares the generated modules' escapedJson with a reference of one regular expression, over random JSON values: the evidence that finding
// each string by its quotes escapes what reading each string as a token escapes, and that the text still reads as the value. The reference
// is plainer, but can't be generated: its repeated group overflows the JavaScript engine's stack on a string of some 10 million characters. Called by
// EscapedJsonTests as `node src/json-escapes.mjs <folder> <seed> <count>`, the folder holding module.ts, which exports the helper. Writes
// results.json beside it, { "escaped": how many texts the helper changed, "differ": the first texts of a different answer }.
import { writeFile } from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

const [folder, seed, count] = process.argv.slice(2)
const { escapedJson } = await import(pathToFileURL(path.join(folder, 'module.ts')).href)

const reference = (text) =>
  text.replace(/"(?:[^"\\]|\\.)*"(:?)/g, (s, key) =>
    key === ':' ? s : s.replace(/[^ -\x7f]/g, (c) => '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0')),
  )

// A linear congruential generator: the same values on every run of a seed, which Math.random can't give.
let state = Number(seed) >>> 0
const below = (n) => {
  state = (Math.imul(state, 1664525) + 1013904223) >>> 0
  return Math.floor((state / 2 ** 32) * n)
}
const pick = (from) => from[below(from.length)]
const many = (most, make) => Array.from({ length: below(most) }, make)

const pieces = ['"', '\\', '\\"', '":', '\n', '\u0001', '\x7f', '\x80', '\ud800', '\udc00', ' ', ' ', '😀', 'é', 'Ω', 'a', ':', ',', '{', '}']
const string = () => many(8, () => pick(pieces)).join('')
const value = (depth) => {
  const kind = below(depth > 3 ? 3 : 6)
  if (kind === 0) return pick([1, -1e-9, true, null])
  if (kind < 3) return string()
  return kind < 4 ? many(4, () => value(depth + 1)) : Object.fromEntries(many(4, () => [string(), value(depth + 1)]))
}

let escaped = 0
const differ = []
for (let i = 0; i < Number(count); i++) {
  const text = JSON.stringify(value(0))
  const answer = escapedJson(text)
  if (answer !== text) escaped++
  if ((answer !== reference(text) || JSON.stringify(JSON.parse(answer)) !== text) && differ.length < 20) differ.push(`${text}: ${answer}, not ${reference(text)}`)
}
await writeFile(path.join(folder, 'results.json'), JSON.stringify({ escaped, differ }))
console.log(`${count} texts`)
