// The reader: the text as JSON, its version, the schema, then what a schema can't say.
import { checker } from "./check.mjs";
import { IrFormatError } from "./error.mjs";
import { Digits, isText, parse } from "./parse.mjs";
import { checkRules } from "./rules.mjs";
import { schema } from "./schema.mjs";

const { check } = checker(/** @type {import("./check.mjs").SchemaObject} */ (schema));

/** @type {typeof import("../api.d.mts").readableVersions} */
export const readableVersions = Object.freeze([.../** @type {any} */ (schema).properties.irVersion.enum]);

/** @type {typeof import("../api.d.mts").readIr} */
export const readIr = (text) => {
  const { value, problem, twice } = parse(text);

  // The version first: a file of another version may differ anywhere, so nothing else in it is judged.
  if (typeof value === "object" && value !== null && !Array.isArray(value) && !(value instanceof Digits)) {
    const version = Object.hasOwn(value, "irVersion") ? /** @type {Record<string, unknown>} */ (value).irVersion : undefined;
    if (version === undefined) throw new IrFormatError("$.irVersion", "is missing, so this is not a haruspex IR file.");
    if (twice.has("$.irVersion")) throw new IrFormatError("$.irVersion", "appears twice.");
    if (typeof version !== "string") throw new IrFormatError("$.irVersion", "must be a string.");
    if (!readableVersions.some((readable) => readable === version)) {
      throw new IrFormatError(
        "$.irVersion",
        `is ${JSON.stringify(version)}, and this reader reads IR ${readableVersions.join(", ")} only. Write the file again from its source with haruspex generate, or use the version of this package that reads it.`,
      );
    }
  }
  if (problem !== null) throw problem;
  const wrong = check(value);
  if (wrong !== null) throw new IrFormatError(wrong.path, wrong.problem);
  const document = /** @type {import("../types.d.mts").IrDocument} */ (withNumbers(value));
  checkRules(document);
  return document;
};

/** @type {typeof import("../api.d.mts").versionOf} */
export const versionOf = (text) => {
  try {
    const { value } = parse(text);
    if (typeof value !== "object" || value === null || !Object.hasOwn(value, "irVersion")) return null;
    const { irVersion } = /** @type {Record<string, unknown>} */ (value);
    return typeof irVersion === "string" && isText(irVersion) ? irVersion : null;
  } catch (error) {
    if (error instanceof IrFormatError) return null;
    throw error;
  }
};

/**
 * The checked value as the types say it: each count a JavaScript number, and each number that is a fact its digits. In place,
 * since nothing else holds the value.
 * @param {unknown} value
 * @returns {unknown}
 */
function withNumbers(value) {
  if (value instanceof Digits) return value.isCount ? Number(value.text) + 0 : { text: value.text };
  if (typeof value !== "object" || value === null) return value;
  const held = /** @type {Record<string, unknown>} */ (value);
  for (const key of Object.keys(held)) {
    const given = held[key];
    // Never an assignment to __proto__: no key of that name holds a number itself, and what it holds is changed in place.
    if (given instanceof Digits) held[key] = withNumbers(given);
    else withNumbers(given);
  }
  return value;
}
