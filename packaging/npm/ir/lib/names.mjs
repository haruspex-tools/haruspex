// Names: what is an identifier, what TypeScript keeps for itself, and how the IR writes a key in a path.

const identifier = /^[A-Za-z_$][A-Za-z0-9_$]*$/;

/** @type {typeof import("../api.d.mts").isIdentifier} */
export const isIdentifier = (name) => identifier.test(name);

/**
 * What haruspex escapes in a path beyond what JSON must: a character that isn't seen (a control, a separator or a space of
 * another width), one Unicode hasn't assigned or leaves to private use, and one outside the basic plane.
 */
const escaped = /[\p{Cc}\p{Cn}\p{Co}\p{Zl}\p{Zp}\u00a0\u1680\u2000-\u200a\u202f\u205f\u3000\ufeff]|[\u{10000}-\u{10ffff}]/gu;

/** A character as JSON's escapes of its code units, in capitals as haruspex writes them. @param {string} character */
const escape = (character) => character.replace(/[^]/g, (unit) => `\\u${unit.charCodeAt(0).toString(16).toUpperCase().padStart(4, "0")}`);

/** @type {typeof import("../api.d.mts").pathKey} */
export const pathKey = (key) => {
  if (isIdentifier(key)) return `.${key}`;
  // An escaped backslash is matched whole, so that the text after it isn't taken for an escape of its own.
  const json = JSON.stringify(key).replace(/\\(?:u[0-9a-f]{4}|[^u])/g, (unit) => (unit[1] === "u" ? `\\u${unit.slice(2).toUpperCase()}` : unit));
  return `[${json.replace(escaped, escape)}]`;
};

/**
 * A name with its letters' case folded as haruspex folds it to compare two (.NET's ordinal comparison that ignores case):
 * character by character, so one never becomes two. JavaScript's capitals differ in two ways. Those of U+0131 and U+017F are the
 * ASCII I and S, which haruspex keeps apart from them. And a Greek letter with an iota below has a capital of one
 * character that toUpperCase gives as two, so such a pair meets in its small letter. A script newer than haruspex's Unicode
 * version may still be folded here and not there.
 * @param {string} name
 */
export const folded = (name) => name.replace(/[^]/gu, (c) => {
  const capital = c.toUpperCase();
  if ([...capital].length === 1) return capital < "\u0080" && c >= "\u0080" ? c : capital;
  const small = c.toLowerCase();
  return [...small].length === 1 ? small : c;
});

const reserved = new Set([
  // ECMAScript's reserved words, strict mode's included, since a module runs in strict mode.
  ..."await break case catch class const continue debugger default delete do else enum export extends false finally for function".split(" "),
  ..."if implements import in instanceof interface let new null package private protected public return static super switch".split(" "),
  ..."this throw true try typeof var void while with yield arguments eval".split(" "),
  // TypeScript's built-in type names, which a type alias can't take.
  ..."any bigint boolean never number object string symbol undefined unknown".split(" "),
]);

/** @type {typeof import("../api.d.mts").isReserved} */
export const isReserved = (name) => reserved.has(name);

/** @type {typeof import("../api.d.mts").isUnusableKey} */
export const isUnusableKey = (key) => key === "__proto__";

/** @type {typeof import("../api.d.mts").isInheritedMember} */
export const isInheritedMember = (name) => Object.hasOwn(Object.prototype, name);

/** @type {typeof import("../api.d.mts").schemaName} */
export const schemaName = (name) => `${name}Schema`;

/** @type {typeof import("../api.d.mts").parametersName} */
export const parametersName = (name) => `${name}Params`;

/** @type {typeof import("../api.d.mts").outputName} */
export const outputName = (name) => `${name}Output`;

/** @type {typeof import("../api.d.mts").parameterKey} */
export const parameterKey = (parameter) => parameter.name.replace(/^@/, "");
