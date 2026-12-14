// Values the IR excludes, each made from one SQL Server returned by breaking one claim: a null where none can be, or a key
// left out that is always there.
import { pathKey } from "./names.mjs";
import { parse } from "./parse.mjs";
import { rowFields } from "./rows.mjs";
import { typeNamed } from "./walk.mjs";
import { textOf } from "./views.mjs";

/** @typedef {import("../types.d.mts").IrDocument} IrDocument */
/** @typedef {import("../types.d.mts").IrResult} IrResult */
/** @typedef {import("../types.d.mts").IrType} IrType */
/** @typedef {import("./views.mjs").Result} Result */
/** @typedef {Pick<import("../conformance.d.mts").ConformancePlace, "path" | "claim" | "inJsonText"> & { readonly variant: string }} Broken */
/** @typedef {{ readonly json: boolean, readonly text: boolean, readonly path: string, readonly variant: string, readonly put: (value: unknown) => unknown }} At */

/**
 * The results with one claim broken, once for each place and claim of the procedure not in `seen`, which gains them. Variants of a
 * union share their paths, and each claims its own, so a place is also which variants it is in.
 * @param {IrDocument} document
 * @param {readonly IrResult[]} listed
 * @param {readonly Result[]} results
 * @param {"json" | "mssql"} view
 * @param {Set<string>} seen
 */
export function* excluded(document, listed, results, view, seen) {
  for (const [i, result] of listed.entries()) {
    const given = results[i];
    if (given === undefined) continue;
    const mayBeNull = result.encoding === "json" && (result.mayBeAbsent || result.mayBeMissing);
    const at = { json: view === "json", text: false, path: `results[${i}]`, variant: "", put: (/** @type {unknown} */ value) => value };
    for (const { value, variant, ...broken } of slot(document, result.type, mayBeNull, given.value, at)) {
      const key = `${broken.claim} ${variant} ${broken.path}`;
      // A union's variants share a path, and a value that breaks one variant's claim may be a value of another: sent only when
      // nothing the IR allows there is this value.
      if (seen.has(key) || mayBe(document, result.type, mayBeNull, value)) continue;
      seen.add(key);
      yield { ...broken, encoding: result.encoding, results: results.map((other, j) => (j === i ? { value } : other)) };
    }
  }
}

/** Whether a value is an object of keys, and not a list, a number's digits, a date or bytes. @param {unknown} value @returns {value is Record<string, unknown>} */
const isKeyed = (value) => typeof value === "object" && value !== null && Object.getPrototypeOf(value) === Object.prototype;

/**
 * What can be broken where a value of this type stands: the value itself, made null, and what is inside it.
 * @param {IrDocument} document
 * @param {IrType} type
 * @param {boolean} nullable
 * @param {unknown} value
 * @param {At} at
 * @returns {Generator<Broken & { value: unknown }>}
 */
function* slot(document, type, nullable, value, at) {
  if (value === null) return;
  if (!mayBe(document, type, nullable, null)) yield { path: at.path, variant: at.variant, claim: "never-null", inJsonText: at.text, value: at.put(null) };
  yield* inside(document, type, value, at);
}

/** @param {IrDocument} document @param {IrType} type @param {unknown} value @param {At} at @returns {Generator<Broken & { value: unknown }>} */
function* inside(document, type, value, at) {
  if ("ref" in type) {
    if (!isKeyed(value)) return;
    for (const field of rowFields(typeNamed(document, type.ref))) {
      if (!Object.hasOwn(value, field.name)) continue;
      const path = at.path + pathKey(field.name);
      if (field.presence === "always") {
        const without = Object.fromEntries(Object.entries(value).filter(([key]) => key !== field.name));
        yield { path, variant: at.variant, claim: "always-present", inJsonText: at.text, value: at.put(without) };
      }
      yield* slot(document, field.type, field.nullable, value[field.name], { ...at, path, put: (held) => at.put(withKey(value, field.name, held)) });
    }
    return;
  }
  switch (type.kind) {
    case "array":
      if (!Array.isArray(value)) return;
      for (const [i, item] of value.entries()) {
        yield* slot(document, type.items, type.itemsNullable === true, item, { ...at, path: `${at.path}[]`, put: (held) => at.put(withItem(value, i, held)) });
      }
      return;
    case "tuple":
      if (!Array.isArray(value) || value.length !== type.items.length) return;
      for (const [i, element] of type.items.entries()) {
        yield* slot(document, element.type, element.nullable, value[i], { ...at, path: `${at.path}[${i}]`, put: (held) => at.put(withItem(value, i, held)) });
      }
      return;
    case "record":
      if (!isKeyed(value)) return;
      for (const [key, held] of Object.entries(value)) {
        yield* slot(document, type.values, type.valuesNullable, held, { ...at, path: `${at.path}{}`, put: (other) => at.put(withKey(value, key, other)) });
      }
      return;
    case "union":
      for (const [i, variant] of type.variants.entries()) {
        if (mayBe(document, variant, false, value, true)) yield* inside(document, variant, value, { ...at, variant: `${at.variant}${at.path}|${i}` });
      }
      return;
    case "json-text": {
      if (type.content === undefined || typeof value !== "string") return;
      yield* slot(document, type.content, false, parse(value).value, { json: true, text: true, path: `${at.path}<json>`, variant: at.variant, put: (held) => at.put(textOf(held)) });
      return;
    }
    default:
      return;
  }
}

/** An object with one key's value changed, its keys in the same order. @param {Record<string, unknown>} object @param {string} key @param {unknown} value */
const withKey = (object, key, value) => Object.fromEntries(Object.entries(object).map(([name, held]) => [name, name === key ? value : held]));

/** A list with one item changed. @param {readonly unknown[]} list @param {number} at @param {unknown} value */
const withItem = (list, at, value) => list.map((item, i) => (i === at ? value : item));

/**
 * Whether the IR may allow a value here. It looks only at nulls, keys and what nests in what, and says yes to everything else, so a
 * no is certain and a yes isn't: a value is sent as excluded only on a no.
 * @param {IrDocument} document
 * @param {IrType} type
 * @param {boolean} nullable
 * @param {unknown} value
 * @param {boolean} [onlyListed] Whether a key that its type doesn't list is a no too, unless the type is open. That tells which of
 * a union's variants a returned value is, and is no ground to call a value excluded.
 * @returns {boolean}
 */
export function mayBe(document, type, nullable, value, onlyListed = false) {
  if (value === null && nullable) return true;
  if ("ref" in type) {
    if (!isKeyed(value)) return false;
    const row = typeNamed(document, type.ref);
    const fields = rowFields(row);
    if (onlyListed && !row.open && Object.keys(value).some((key) => !fields.some(({ name }) => name === key))) return false;
    return fields.every((field) => {
      if (!Object.hasOwn(value, field.name)) return field.presence !== "always";
      // FOR JSON leaves such a key out, and a backend may take it as null all the same.
      return mayBe(document, field.type, field.nullable || field.presence === "omitted-when-null", value[field.name], onlyListed);
    });
  }
  switch (type.kind) {
    case "unknown":
    case "import":
      return true;
    case "any-json":
      return value !== null || type.objectOrArray !== true;
    case "array":
      return Array.isArray(value) && value.every((item) => mayBe(document, type.items, type.itemsNullable === true, item, onlyListed));
    case "tuple":
      return Array.isArray(value) && value.length === type.items.length && type.items.every((element, i) => mayBe(document, element.type, element.nullable, value[i], onlyListed));
    case "record":
      return isKeyed(value) && Object.values(value).every((held) => mayBe(document, type.values, type.valuesNullable, held, onlyListed));
    case "union":
      return type.variants.some((variant) => mayBe(document, variant, false, value, onlyListed));
    case "json-text":
      return typeof value === "string" && (type.content === undefined || mayBe(document, type.content, false, parse(value).value, onlyListed));
    default:
      return value !== null && !Array.isArray(value) && !isKeyed(value);
  }
}
