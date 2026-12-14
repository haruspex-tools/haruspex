// What became of an accepted value on its way through a check.
import { pathKey } from "./names.mjs";
import { Digits, parse } from "./parse.mjs";
import { textOf } from "./views.mjs";

/**
 * Each thing in `given` that `kept` lacks or has another of, in words: a key, an item, a null, a boolean, a number, a Date or bytes.
 * A check may turn a value into another form (a string into a Date, a null into undefined, JSON text into what it holds), and that
 * is not a loss. What a string holds is compared only where it is a number, or JSON, in its other form.
 * @param {unknown} given The kit's own value: a number of the json view is its digits.
 * @param {unknown} kept
 * @param {string} [at]
 * @returns {string[]}
 */
export function lost(given, kept, at = "") {
  const where = at === "" ? "the whole value" : at;
  const other = () => [`${where} is ${shown(given)}, and came back as ${shown(kept)}`];
  if (given === undefined) return [];
  if (given === null) return kept === null || kept === undefined ? [] : other();
  if (kept === null || kept === undefined) return [`${where} came back as ${kept}`];
  if (Array.isArray(given)) {
    if (!Array.isArray(kept)) return [`${where} is a list, and came back as none`];
    if (kept.length !== given.length) return [`${where} holds ${given.length} items, and came back with ${kept.length}`];
    return given.flatMap((item, i) => lost(item, kept[i], `${at}[${i}]`));
  }
  if (given instanceof Digits || typeof given === "number") return sameNumber(given, kept) ? [] : other();
  if (given instanceof Date) return kept instanceof Date && kept.getTime() !== given.getTime() ? other() : [];
  if (given instanceof Uint8Array) {
    const changed = kept instanceof Uint8Array && (kept.length !== given.length || given.some((byte, i) => kept[i] !== byte));
    return changed ? [`${where} came back with other bytes`] : [];
  }
  if (typeof given === "boolean") return typeof kept === "boolean" && kept !== given ? other() : [];
  if (typeof given === "object") {
    if (typeof kept !== "object" || Array.isArray(kept)) return [`${where} is an object, and came back as none`];
    return Object.entries(given).flatMap(([key, held]) => {
      const path = at + pathKey(key);
      return Object.hasOwn(kept, key) ? lost(held, /** @type {Record<string, unknown>} */ (kept)[key], path) : [`the key ${path} was dropped`];
    });
  }
  if (typeof given !== "string") return [];
  if (typeof kept === "number" || typeof kept === "bigint") return decimal(given) === undefined || decimal(given) === decimal(String(kept)) ? [] : other();
  // JSON text that came back parsed is held to what it says. Anything else made of a string (a Date, a class) is the check's own.
  if (typeof kept === "object" && (Array.isArray(kept) || Object.getPrototypeOf(kept) === Object.prototype)) {
    let held;
    try {
      held = parse(given).value;
    } catch {
      return [];
    }
    return lost(held, kept, `${at}<json>`);
  }
  return [];
}

/**
 * Whether a number came back as itself. As a JavaScript number it may be the nearest one, which is all `JSON.parse` gives; a bigint
 * or a number's text must have its digits. Anything else made of it is the check's own.
 * @param {number | Digits} given
 * @param {unknown} kept
 */
function sameNumber(given, kept) {
  if (typeof kept === "number") return kept === (given instanceof Digits ? Number(given.text) : given);
  if (typeof kept !== "bigint" && typeof kept !== "string") return true;
  const text = decimal(String(kept));
  if (text === undefined) return true;
  return given instanceof Digits ? text === decimal(given.text) : Number(kept) === given;
}

/** A number's text in one form, its digits and the power of ten they stand at, or undefined for other text. @param {string} text */
function decimal(text) {
  const [, sign, whole, fraction = "", power = "0"] = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(text) ?? [];
  if (whole === undefined) return undefined;
  const held = (whole + fraction).replace(/^0+/, "");
  const digits = held.replace(/0+$/, "");
  return digits === "" ? "0" : `${sign}${digits}e${Number(power) - fraction.length + held.length - digits.length}`;
}

/** @param {unknown} value */
const shown = (value) => (typeof value === "bigint" ? String(value) : textOf(value));
