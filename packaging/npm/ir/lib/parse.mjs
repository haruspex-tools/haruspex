// JSON's text as values, in which a number keeps its digits and a key given twice is noticed: JSON.parse rounds the one and
// drops the other.
import { IrFormatError } from "./error.mjs";
import { pathKey } from "./names.mjs";

/** @typedef {import("../api.d.mts").IrFormatError} FormatError */

/**
 * The deepest nesting read. haruspex's own reader goes to 1,000, about as deep as the checks here can go on the stack Node
 * gives by default when nothing else is on it; half of that is refused in words, wherever it is called from. The deepest
 * of the documents in haruspex's own tests nests 15.
 */
const maxDepth = 500;

/** A number of the text, as it is written. The reader turns a count into a JavaScript number, once the schema says it is one. */
export class Digits {
  /** @param {string} text */
  constructor(text) {
    this.text = text;
    this.isCount = false;
  }
}

const space = /[ \t\n\r]*/y;
const string = /"(?:[^"\\\u0000-\u001f]|\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4}))*"/y;
const number = /-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?/y;
const word = /true|false|null/y;
const loneSurrogate = /\p{Surrogate}/u;

/** Whether a string is text: no half of a UTF-16 surrogate pair stands in it alone. @param {string} value */
export const isText = (value) => !loneSurrogate.test(value);

/**
 * The text's value, and the first thing in it that JSON allows and the IR doesn't: a key given twice in one object, or text
 * that escapes half of a surrogate pair alone. The reader says which version the document is before it says either.
 * @param {string} text
 * @returns {{ value: unknown, problem: FormatError | null, twice: Set<string> }}
 */
export function parse(text) {
  let at = 0;
  /** @type {FormatError | null} */
  let problem = null;
  /** @type {Set<string>} */
  const twice = new Set();

  /** @param {string} what @returns {never} */
  const fail = (what) => {
    const before = text.slice(0, at).split("\n");
    throw new IrFormatError("$", `is not JSON at line ${before.length}, column ${(before.at(-1) ?? "").length + 1}: ${what}.`);
  };

  /** @param {RegExp} pattern */
  const take = (pattern) => {
    pattern.lastIndex = at;
    const found = pattern.exec(text);
    if (found === null) return null;
    at = pattern.lastIndex;
    return found[0];
  };

  const next = () => {
    take(space);
    return text[at];
  };

  /** @param {string} path @param {string} what */
  const takeString = (path, what) => {
    const token = take(string) ?? fail("a string was expected, closed and with its control characters escaped");
    /** @type {string} */
    const value = JSON.parse(token);
    if (!isText(value)) problem ??= new IrFormatError(path, `${what} is not text: it has half of a UTF-16 surrogate pair alone.`);
    return value;
  };

  /** @param {string} path @param {number} depth @returns {unknown} */
  const value = (path, depth) => {
    const first = next();
    if (first === "{" || first === "[") {
      if (depth === maxDepth) fail(`it nests deeper than ${maxDepth}, the deepest this reads`);
      at++;
      return first === "{" ? object(path, depth + 1) : array(path, depth + 1);
    }
    if (first === '"') return takeString(path, "is a string that");
    const digits = take(number);
    if (digits !== null) return new Digits(digits);
    const name = take(word) ?? fail(first === undefined ? "it ends where a value was expected" : "a value was expected");
    return name === "null" ? null : name === "true";
  };

  /** @param {string} path @param {number} depth */
  const object = (path, depth) => {
    /** @type {Record<string, unknown>} */
    const properties = {};
    if (next() === "}") {
      at++;
      return properties;
    }
    for (;;) {
      next();
      const key = takeString(path, "has a key that");
      const keyPath = path + pathKey(key);
      if (next() !== ":") fail("a colon was expected after a key");
      at++;
      const given = value(keyPath, depth);
      if (Object.hasOwn(properties, key)) {
        twice.add(keyPath);
        problem ??= new IrFormatError(keyPath, "appears twice.");
      }
      // Defined, not assigned: assigning __proto__ would set the object's prototype and lose the key.
      Object.defineProperty(properties, key, { value: given, enumerable: true, configurable: true, writable: true });
      const after = next();
      if (after !== "," && after !== "}") fail("a comma or the object's end was expected");
      at++;
      if (after === "}") return properties;
    }
  };

  /** @param {string} path @param {number} depth */
  const array = (path, depth) => {
    /** @type {unknown[]} */
    const items = [];
    if (next() === "]") {
      at++;
      return items;
    }
    for (;;) {
      items.push(value(`${path}[${items.length}]`, depth));
      const after = next();
      if (after !== "," && after !== "]") fail("a comma or the array's end was expected");
      at++;
      if (after === "]") return items;
    }
  };

  const root = value("$", 0);
  if (next() !== undefined) fail("it goes on after its value ends");
  return { value: root, problem, twice };
}
