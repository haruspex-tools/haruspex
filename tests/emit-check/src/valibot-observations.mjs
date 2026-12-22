// What the pinned Valibot accepts, for the choices the Valibot emitter makes on it (ValibotObservationTests): which of its own checks
// it uses and which it writes otherwise, and why. Called as `node src/valibot-observations.mjs <folder>`, the folder holding
// module.ts, a generated Valibot module whose AnyRowSchema takes { v } of any JSON value, so that the module's own schema of one
// is observed as it is written. Prints one JSON object of the results.
import path from 'node:path'
import { pathToFileURL } from 'node:url'
import * as v from 'valibot'

const module = await import(pathToFileURL(path.join(process.argv[2], 'module.ts')).href)
const ok = (schema, value) => v.safeParse(schema, value).success

// The module's schema of any JSON value, against what JSON.parse gives and what it never does.
const values = { number: 1, string: 'a', null: null, boolean: true, object: { a: [1, { b: null }] }, array: [1, 2], undefined, function: () => 1, nan: NaN, infinity: Infinity, date: new Date(0), bigint: 10n }
const json = Object.fromEntries(Object.entries(values).map(([k, x]) => [k, ok(module.AnyRowSchema, { v: x })]))

// Lengths: two characters outside the Basic Multilingual Plane are four UTF-16 code units and eight bytes of UTF-8; é is one unit
// and two bytes.
const astral = '\u{1F600}\u{1F600}'
const lengths = {
  'maxLength 4': ok(v.pipe(v.string(), v.maxLength(4)), astral),
  'maxLength 3': ok(v.pipe(v.string(), v.maxLength(3)), astral),
  'length 4': ok(v.pipe(v.string(), v.length(4)), astral),
  'maxBytes 8': ok(v.pipe(v.string(), v.maxBytes(8)), astral),
  'maxBytes 7': ok(v.pipe(v.string(), v.maxBytes(7)), astral),
  'bytes 2 of é': ok(v.pipe(v.string(), v.bytes(2)), 'é'),
}

// Objects, records and tuples: what each does with an array, and with a key or an item it doesn't list.
const objects = {
  'object takes []': ok(v.object({ a: v.optional(v.number()) }), []),
  'object takes [1]': ok(v.object({ a: v.optional(v.number()) }), [1]),
  'looseObject takes []': ok(v.looseObject({ a: v.optional(v.number()) }), []),
  'strictObject takes []': ok(v.strictObject({ a: v.optional(v.number()) }), []),
  'object with a required key takes []': ok(v.object({ a: v.number() }), []),
  'record takes [1]': ok(v.record(v.string(), v.number()), [1]),
  'strictObject takes [1]': ok(v.strictObject({ a: v.optional(v.number()) }), [1]),
  'object with a required length takes [1, 2]': ok(v.object({ length: v.number() }), [1, 2]),
  'looseObject gives [{}] as {"0":{}}': JSON.stringify(v.parse(v.looseObject({ a: v.optional(v.number()) }), [{}])) === '{"0":{}}',
  'record gives [{}] as {"0":{}}': JSON.stringify(v.parse(v.record(v.string(), v.unknown()), [{}])) === '{"0":{}}',
  'record drops constructor and prototype, unchecked': JSON.stringify(v.parse(v.record(v.string(), v.number()), { a: 1, constructor: 'x', prototype: 'y' })) === '{"a":1}',
  'looseObject drops constructor and prototype': JSON.stringify(v.parse(v.looseObject({ a: v.number() }), { a: 1, b: 2, constructor: 'x', prototype: 'y' })) === '{"a":1,"b":2}',
  'objectWithRest keeps them where they are listed': JSON.stringify(v.parse(v.objectWithRest({ constructor: v.string(), prototype: v.string() }, v.number()), { a: 1, constructor: 'x', prototype: 'y' })) === '{"constructor":"x","prototype":"y","a":1}',
  'strictObject refuses constructor': !ok(v.strictObject({ a: v.number() }), { a: 1, constructor: 'x' }),
  'object drops an unknown key': JSON.stringify(v.parse(v.object({ a: v.number() }), { a: 1, b: 2 })) === '{"a":1}',
  'strictObject refuses an unknown key': !ok(v.strictObject({ a: v.number() }), { a: 1, b: 2 }),
  'tuple drops an extra item': JSON.stringify(v.parse(v.tuple([v.number()]), [1, 2])) === '[1]',
  'strictTuple refuses an extra item': !ok(v.strictTuple([v.number()]), [1, 2]),
  'a described optional key may be left out': ok(v.object({ a: v.pipe(v.optional(v.number()), v.description('d')) }), {}),
}

// An optional key an object doesn't have, by its name: whether the object is taken.
const absent = Object.fromEntries(['constructor', 'valueOf', 'prototype', 'a'].flatMap((key) => [
  [key, ok(v.object({ [key]: v.optional(v.number()) }), {})],
  [`never ${key}`, ok(v.object({ [key]: v.optional(v.never()) }), {})],
]))

// Which of the names an array inherits, with its own length, are keys an object schema requires and [] has. In an object
// literal __proto__ sets the prototype, so the entries are made from a list.
const inherited = ['length', ...Object.getOwnPropertyNames(Array.prototype), ...Object.getOwnPropertyNames(Object.prototype), 'name', '0']
const members = Object.fromEntries(inherited.map((name) => [name, ok(v.object(Object.fromEntries([[name, v.unknown()]])), [])]))

// Numbers: v.number() takes an infinity; v.finite() refuses one; v.multipleOf refuses true multiples of a decimal step.
const numbers = {
  'number takes Infinity': ok(v.number(), Infinity),
  'number takes NaN': ok(v.number(), NaN),
  'finite takes Infinity': ok(v.pipe(v.number(), v.finite()), Infinity),
  'integer takes 1e300': ok(v.pipe(v.number(), v.integer()), 1e300),
  'safeInteger takes 2^53': ok(v.pipe(v.number(), v.safeInteger()), 2 ** 53),
  'multipleOf 0.01 takes 0.29': ok(v.pipe(v.number(), v.multipleOf(0.01)), 0.29),
  'multipleOf 0.01 takes 1.1': ok(v.pipe(v.number(), v.multipleOf(0.01)), 1.1),
}

// Valibot's own string formats, on forms a server writes and Zod's checks accept.
const formats = {
  'uuid takes a version 0 GUID': ok(v.pipe(v.string(), v.uuid()), '6F9619FF-8B86-0011-B42D-00C04FC964FF'),
  'uuid takes an RFC 4122 UUID': ok(v.pipe(v.string(), v.uuid()), '6F9619FF-8B86-4011-B42D-00C04FC964FF'),
  'isoTime takes 09:30:00': ok(v.pipe(v.string(), v.isoTime()), '09:30:00'),
  'isoTimeSecond takes 09:30:00.1234567': ok(v.pipe(v.string(), v.isoTimeSecond()), '09:30:00.1234567'),
  'isoDateTime takes 2026-11-21T09:30:00': ok(v.pipe(v.string(), v.isoDateTime()), '2026-11-21T09:30:00'),
  'isoTimestamp takes 2026-11-21T09:30:00.1234567+01:00': ok(v.pipe(v.string(), v.isoTimestamp()), '2026-11-21T09:30:00.1234567+01:00'),
  'isoDate takes 2026-02-30': ok(v.pipe(v.string(), v.isoDate()), '2026-02-30'),
}

process.stdout.write(JSON.stringify({ json, lengths, objects, absent, members, numbers, formats }, null, 1))
