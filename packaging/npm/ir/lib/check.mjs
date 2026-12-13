// The part of JSON Schema the IR's schema uses, checked of a parsed document. The whole schema is checked, so that the reader
// refuses what the format refuses: an object with a key the reader doesn't know is a claim it would otherwise drop.
import { Digits } from "./parse.mjs";
import { pathKey } from "./names.mjs";

/**
 * @typedef {boolean | SchemaObject} Schema
 * @typedef {{ [keyword: string]: any }} SchemaObject
 * @typedef {object} Problem
 * @property {string} path
 * @property {number} depth How many steps into the document the path is.
 * @property {number} weight Of two problems at one depth, the higher says more of what the value was meant to be.
 * @property {string} problem
 * @property {{ given: unknown, values: readonly unknown[] }} [among] For a value that is none of a closed set, it and the set.
 */

/** @param {unknown} value @returns {value is Record<string, unknown>} */
const isObject = (value) => typeof value === "object" && value !== null && !Array.isArray(value) && !(value instanceof Digits);

const article = { object: "an object", array: "an array", string: "a string", boolean: "true or false", null: "null", number: "a number" };
const count = /^(?:-?0|[1-9][0-9]*)$/;
const plain = /^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?$/;

/** @param {unknown} value @param {string} type */
function isOf(value, type) {
  switch (type) {
    case "object":
      return isObject(value);
    case "array":
      return Array.isArray(value);
    case "null":
      return value === null;
    case "number":
    case "integer":
      return value instanceof Digits;
    default:
      return typeof value === type;
  }
}

/** @param {unknown} value */
const shown = (value) => (value instanceof Digits ? value.text : JSON.stringify(value));

/** @param {unknown} value @param {readonly unknown[]} among */
const noneOf = (value, among) =>
  `is ${shown(value)}, ${among.length === 1 ? `but must be ${JSON.stringify(among[0])}` : `which is not one of ${among.map((v) => JSON.stringify(v)).join(", ")}`}.`;

/**
 * The checker of one root schema: what is wrong with a value, or null. The first problem found is reported; of an `anyOf`'s
 * alternatives, the problem of the one the value comes nearest to.
 * @param {SchemaObject} root
 */
export function checker(root) {
  /** @type {Map<string, RegExp>} */
  const patterns = new Map();

  /** @type {WeakSet<SchemaObject>} */
  const known = new WeakSet();

  /** Stops on a keyword the checker doesn't know, the first time it meets each schema. @param {SchemaObject} schema */
  const requireKnown = (schema) => {
    if (known.has(schema)) return;
    const strange = Object.keys(schema).find((keyword) => !keywords.has(keyword));
    if (strange !== undefined) throw new Error(`The schema uses the keyword ${strange}, which its checker doesn't know.`);
    known.add(schema);
  };

  /** The schema a rule that is only a reference names, or the rule. @param {Schema} schema @returns {Schema} */
  const resolved = (schema) => {
    let found = schema;
    while (typeof found === "object" && found.$ref !== undefined && Object.keys(found).length === 1) found = root.$defs[found.$ref.slice("#/$defs/".length)];
    return found;
  };

  /**
   * @param {Schema} rule
   * @param {unknown} value
   * @param {string} path
   * @param {number} depth
   * @returns {Problem | null}
   */
  const check = (rule, value, path, depth) => {
    // Followed here and not by another call, which would spend a third of the stack a deep document has.
    const schema = resolved(rule);
    /** @param {string} problem @param {number} [weight] @returns {Problem} */
    const wrong = (problem, weight = 2) => ({ path, depth, weight, problem });
    if (schema === true) return null;
    if (schema === false) return wrong("is not allowed here.", 1);

    requireKnown(schema);

    if (schema.$ref !== undefined) {
      const problem = check(root.$defs[schema.$ref.slice("#/$defs/".length)], value, path, depth);
      if (problem !== null) return problem;
    }
    if (schema.type !== undefined) {
      /** @type {(keyof typeof article | "integer")[]} */
      const types = [schema.type].flat();
      if (!types.some((type) => isOf(value, type))) {
        return wrong(`must be ${types.map((type) => (type === "integer" ? "a whole number" : article[type])).join(" or ")}.`);
      }
      if (types.includes("integer") && value instanceof Digits) {
        if (!count.test(value.text)) return wrong(`is ${value.text}, which is not a whole number from 0 up.`);
        value.isCount = true;
      }
      if (types.includes("number") && value instanceof Digits && !plain.test(value.text)) return wrong(`is ${value.text}, which is not a plain decimal number such as -12.5.`);
    }
    const values = "const" in schema ? [schema.const] : schema.enum;
    if (values !== undefined && !values.includes(value)) return { ...wrong(noneOf(value, values)), among: { given: value, values } };

    const own =
      typeof value === "string" ? text(schema, value) : value instanceof Digits ? size(schema, value) : Array.isArray(value) ? list(schema, value) : null;
    if (own !== null) return wrong(own);
    if (Array.isArray(value) && schema.items !== undefined) {
      for (const [i, item] of value.entries()) {
        const problem = check(schema.items, item, `${path}[${i}]`, depth + 1);
        if (problem !== null) return problem;
      }
    }
    if (isObject(value)) {
      const problem = properties(schema, value, path, depth);
      if (problem !== null) return problem;
    }

    for (const part of schema.allOf ?? []) {
      const problem = check(part, value, path, depth);
      if (problem !== null) return problem;
    }
    if (schema.anyOf !== undefined) {
      const problem = alternatives(schema.anyOf, value, path, depth);
      if (problem !== null) return problem;
    }
    if (schema.not !== undefined && check(schema.not, value, path, depth) === null) return wrong(refused(schema.not, value));
    if (schema.if !== undefined) {
      const branch = check(schema.if, value, path, depth) === null ? schema.then : schema.else;
      if (branch !== undefined) return check(branch, value, path, depth);
    }
    return null;
  };

  /** @param {SchemaObject} schema @param {string} value */
  const text = (schema, value) => {
    if (schema.minLength !== undefined && [...value].length < schema.minLength) return value === "" ? "is empty." : `is shorter than ${schema.minLength}.`;
    if (schema.pattern !== undefined) {
      const pattern = patterns.get(schema.pattern) ?? new RegExp(schema.pattern, "u");
      patterns.set(schema.pattern, pattern);
      if (!pattern.test(value)) return `is ${JSON.stringify(value)}, which doesn't match ${schema.pattern}.`;
    }
    return null;
  };

  /**
   * A number's bounds. Each is 0 or a count's, so the digits say which side a number is on without a double.
   * @param {SchemaObject} schema
   * @param {Digits} value
   */
  const size = (schema, value) => {
    const negative = value.text.startsWith("-") && /[1-9]/.test(value.text);
    const zero = !/[1-9]/.test(value.text);
    if (schema.minimum !== undefined && (negative || (value.isCount && BigInt(value.text) < BigInt(schema.minimum)))) return `is ${value.text}, below ${schema.minimum}, the least it may be.`;
    if (schema.maximum !== undefined && value.isCount && BigInt(value.text) > BigInt(schema.maximum)) return `is ${value.text}, above ${schema.maximum}, the most it may be.`;
    if (schema.exclusiveMinimum !== undefined && (negative || zero)) return `is ${value.text}, but must be above ${schema.exclusiveMinimum}.`;
    return null;
  };

  /** @param {SchemaObject} schema @param {readonly unknown[]} value */
  const list = (schema, value) => {
    if (schema.minItems !== undefined && value.length < schema.minItems) return value.length === 0 ? "is empty." : `has fewer than ${schema.minItems} items.`;
    if (schema.uniqueItems === true && new Set(value.map(shown)).size < value.length) return "has an item twice.";
    return null;
  };

  /**
   * @param {SchemaObject} schema
   * @param {Record<string, unknown>} value
   * @param {string} path
   * @param {number} depth
   * @returns {Problem | null}
   */
  const properties = (schema, value, path, depth) => {
    const keys = Object.keys(value);
    /** @param {string} key @param {string} problem @returns {Problem} */
    const at = (key, problem) => ({ path: path + pathKey(key), depth: depth + 1, weight: 1, problem });
    /** @type {[string, Schema][]} */
    const declared = Object.entries(schema.properties ?? {});

    // What tells one kind of node from another comes first, so that a node is compared with the others of its own kind only,
    // and a deep document isn't walked once for each kind at each level.
    for (const [key, rule] of declared) {
      if (Object.hasOwn(value, key) && tells(rule)) {
        const problem = check(rule, value[key], path + pathKey(key), depth + 1);
        if (problem !== null) return problem;
      }
    }
    for (const key of schema.required ?? []) if (!Object.hasOwn(value, key)) return at(key, "is missing.");
    if (schema.additionalProperties === false) {
      for (const key of keys) {
        if (!Object.hasOwn(schema.properties ?? {}, key)) return at(key, "is not a property the format has here.");
      }
    }
    if (schema.minProperties !== undefined && keys.length < schema.minProperties) return { path, depth, weight: 2, problem: keys.length === 0 ? "is empty." : `has fewer than ${schema.minProperties} properties.` };
    if (schema.maxProperties !== undefined && keys.length > schema.maxProperties) return { path, depth, weight: 2, problem: `has more than ${schema.maxProperties} properties.` };
    for (const [key, needed] of Object.entries(schema.dependentRequired ?? {})) {
      if (!Object.hasOwn(value, key)) continue;
      for (const other of needed) if (!Object.hasOwn(value, other)) return at(other, `is missing, though ${key} is given.`);
    }
    for (const [key, rule] of declared) {
      if (!Object.hasOwn(value, key) || tells(rule)) continue;
      const problem = check(rule, value[key], path + pathKey(key), depth + 1);
      if (problem !== null) return problem;
    }
    if (typeof schema.additionalProperties === "object") {
      for (const key of keys) {
        if (Object.hasOwn(schema.properties ?? {}, key)) continue;
        const problem = check(schema.additionalProperties, value[key], path + pathKey(key), depth + 1);
        if (problem !== null) return problem;
      }
    }
    for (const [key, rule] of Object.entries(schema.dependentSchemas ?? {})) {
      const problem = Object.hasOwn(value, key) ? check(rule, value, path, depth) : null;
      if (problem !== null) return problem;
    }
    return null;
  };

  /**
   * @param {readonly Schema[]} options
   * @param {unknown} value
   * @param {string} path
   * @param {number} depth
   * @returns {Problem | null}
   */
  const alternatives = (options, value, path, depth) => {
    /** @type {Problem | null} */
    let nearest = null;
    let told = false;
    /** @type {Problem[]} */
    const problems = [];
    for (const option of options) {
      const problem = check(option, value, path, depth);
      if (problem === null) return null;
      problems.push(problem);
      const ofItsKind = isOfKind(resolved(option), value);
      const nearer = nearest === null || (ofItsKind === told ? problem.depth * 3 + problem.weight > nearest.depth * 3 + nearest.weight : ofItsKind);
      if (nearer) {
        nearest = problem;
        told = ofItsKind;
      }
    }
    if (nearest?.among === undefined || told) return nearest;

    // It is of no option's kind, so what it may be is every option's together.
    const { path: at, among } = nearest;
    const values = [...new Set(problems.flatMap((problem) => (problem.path === at ? (problem.among?.values ?? []) : [])))];
    return { ...nearest, problem: noneOf(among.given, values), among: { given: among.given, values } };
  };

  return { check: (/** @type {unknown} */ value) => check(root, value, "$", 0) };
}

/** @param {Schema} rule */
const tells = (rule) => typeof rule === "object" && ("const" in rule || rule.enum !== undefined);

/** Whether a value has what tells `schema`'s kind of node from the others, as a type's `kind` does. @param {Schema} schema @param {unknown} value */
function isOfKind(schema, value) {
  if (typeof schema !== "object" || schema.type !== "object" || !isObject(value)) return false;
  const telling = Object.entries(schema.properties ?? {}).filter(([key, rule]) => tells(rule) && Object.hasOwn(value, key));
  return telling.length > 0 && telling.every(([key, rule]) => ("const" in rule ? rule.const === value[key] : rule.enum.includes(value[key])));
}

/** What is wrong with a value that meets a `not`: what it has that it can't. @param {Schema} rule @param {unknown} value */
function refused(rule, value) {
  const has = typeof rule === "object" && isObject(value) ? requiredTogether(rule).filter((keys) => keys.every((key) => Object.hasOwn(value, key))) : [];
  return has.length === 0 ? "has what the format refuses here." : `has ${has.map((keys) => keys.join(" with ")).join(" and ")}, which it can't have beside the rest of what it says.`;
}

/** The keys each of a rule's alternatives requires together. @param {SchemaObject} rule @returns {string[][]} */
const requiredTogether = (rule) => [...(rule.required === undefined ? [] : [rule.required]), ...(rule.anyOf ?? []).flatMap(requiredTogether)];

/** Every keyword the checker knows. Any other stops it, so that a rule of a new kind is never passed over. */
export const keywords = new Set(
  [
    "$defs $id $ref additionalProperties allOf anyOf const dependentRequired dependentSchemas else enum exclusiveMinimum if items",
    "maxProperties maximum minItems minLength minProperties minimum not pattern properties required then type uniqueItems",
  ].flatMap((line) => line.split(" ")),
);
