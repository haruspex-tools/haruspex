// A backend for haruspex's IR, in one file: for each JSON result, a JavaScript function that says whether a value is what the
// database can return there. docs/writing-a-backend.md explains it.
//
//   node predicates.mjs haruspex.ir.json > checks.mjs
import fs from "node:fs";
import { fewestItems, isIdentifier, mostItems, pathKey, readIr, typeGraph, typeNamed } from "@haruspex.tools/ir";

const document = readIr(fs.readFileSync(process.argv[2], "utf8"));
const graph = typeGraph(document);

/** What was read and not written, each said in the module's own comments rather than left out in silence. */
const notes = [];

/** A JavaScript expression that is true of `value` whenever the IR's claims of `type` are. `at` is where the type is, for a note. */
function check(type, value, at) {
  if ("ref" in type) return `is${type.ref}(${value})`;
  switch (type.kind) {
    case "array": {
      const item = orNull(check(type.items, "item", `${at}[]`), "item", type.itemsNullable === true);
      return all([`Array.isArray(${value})`, ...length(value, type.minItems, type.maxItems), `${value}.every((item) => ${item})`]);
    }
    case "tuple": {
      const items = type.items.map((element, i) => orNull(check(element.type, `${value}[${i}]`, `${at}[${i}]`), `${value}[${i}]`, element.nullable));
      return all([`Array.isArray(${value})`, `${value}.length === ${items.length}`, ...items]);
    }
    case "record":
      return all([`isObject(${value})`, `Object.values(${value}).every((held) => ${orNull(check(type.values, "held", `${at}{}`), "held", type.valuesNullable)})`]);
    case "union":
      return `(${type.variants.map((variant) => check(variant, value, at)).join(" || ")})`;
    case "json-text":
      notes.push(`${at}: what its JSON text holds isn't checked, nor that it is JSON.`);
      return `typeof ${value} === "string"`;
    case "any-json":
      return type.objectOrArray === true ? `(typeof ${value} === "object" && ${value} !== null)` : "true";
    case "import":
      notes.push(`${at}: the application's own type ${type.name}, which isn't checked.`);
      return "true";
    case "unknown":
      notes.push(`${at}: unknown (${type.reason}), so any value passes.`);
      return "true";
    case "number":
      return all([`typeof ${value} === "number"`, ...number(type, value, at)]);
    case "boolean":
      return `typeof ${value} === "boolean"`;
    case "date":
    case "time":
    case "datetime":
    case "uuid":
    case "bytes":
    case "xml":
      // JSON holds each of these as text: bytes in base64, a date as 2026-11-02.
      notes.push(`${at}: ${type.kind}${type.format === undefined ? "" : ` (${type.format})`}, checked only as a string.`);
    // falls through
    case "string":
      return all([`typeof ${value} === "string"`, ...text(type, value, at)]);
    default:
      throw new Error(`${at} is of the kind ${type.kind}, which this backend doesn't know.`);
  }
}

/** The checks of a number's facts. The value came through JSON.parse, so it is the double nearest to what the server sent. */
function number(type, value, at) {
  const checks = [];
  // Number() rounds the bound as JSON.parse rounded the value, so a value within the bound stays within it. A value below an
  // exclusive bound may round to it, so each bound is written inclusive: wider than the claim, and never wrong.
  if (type.min !== undefined) checks.push(`${value} >= ${Number(type.min.value.text)}`);
  if (type.max !== undefined) checks.push(`${value} <= ${Number(type.max.value.text)}`);
  if ([type.min, type.max].some((bound) => bound?.inclusive === false)) notes.push(`${at}: its exclusive bound is checked as an inclusive one.`);
  const isInteger = ["uint8", "int16", "int32", "int64"].includes(type.format);
  if (isInteger && (type.min === undefined || type.max === undefined)) notes.push(`${at}: the range of ${type.format} isn't checked.`);
  if (type.digits !== undefined) notes.push(`${at}: that it has at most ${type.digits.precision} digits, ${type.digits.scale} of them after the point, isn't checked.`);
  if (isInteger || type.whole !== undefined || type.digits?.scale === 0) checks.push(`Number.isInteger(${value})`);
  if (type.step !== undefined) notes.push(`${at}: that it is a multiple of ${type.step.value.text} isn't checked.`);
  return [...checks, ...values(type, value, at)];
}

/** The checks of a string's facts. */
function text(type, value, at) {
  const checks = [];
  const most = type.length ?? type.maxLength;
  // A string's own length counts UTF-16 code units, and spreading it gives its code points.
  const count = (unit) => (unit === "code-points" ? `[...${value}].length` : `${value}.length`);
  if (most?.unit === "bytes") notes.push(`${at}: its length of ${most.value} bytes isn't checked.`);
  else if (most !== undefined) checks.push(`${count(most.unit)} ${type.length === undefined ? "<=" : "==="} ${most.value}`);
  if (type.minLength !== undefined) checks.push(`${count(type.minLength.unit)} >= ${type.minLength.value}`);
  return [...checks, ...values(type, value, at)];
}

/** The check of a value set, where the value that arrives is proved to be one of its members as written. */
function values(type, value, at) {
  if (type.values === undefined) return [];
  if (type.values.match !== "exact") {
    notes.push(`${at}: its value set isn't checked, since a value may arrive written another way (${type.values.match}).`);
    return [];
  }
  const members = type.values.items.map((item) => (typeof item === "string" ? item : Number(item.text)));
  return [`${JSON.stringify(members)}.includes(${value})`];
}

/** The checks of an object type's fields. */
function fields(name) {
  const type = typeNamed(document, name);
  if (type.open !== true) notes.push("A key that a type doesn't list is let through, as a later version of the database may add one.");
  return type.fields.map((field) => {
    const value = `value[${JSON.stringify(field.name)}]`;
    // A key left out when its value is null is never there with a null.
    const held = orNull(check(field.type, value, `${name}${pathKey(field.name)}`), value, field.nullable && field.presence !== "omitted-when-null");
    const there = `Object.hasOwn(value, ${JSON.stringify(field.name)})`;
    return field.presence === "always" ? all([there, held]) : `(!${there} || ${held})`;
  });
}

const length = (value, fewest, most) => [
  ...(fewest == null ? [] : [`${value}.length >= ${fewest}`]),
  ...(most == null ? [] : [`${value}.length <= ${most}`]),
];
// A check of "true" lets a null through already, whatever its holder says: any JSON may be the JSON null, and an unknown anything.
const orNull = (check, value, nullable) => (nullable && check !== "true" ? `(${value} === null || ${check})` : check);
const all = (checks) => (checks.length === 1 ? checks[0] : `(${checks.join(" && ")})`);

/** One exported function. Its name is code, so a name that isn't an identifier stops the backend. */
function predicate(name, checks) {
  if (!isIdentifier(name)) throw new Error(`${JSON.stringify(name)} can't be part of a function's name; give it one in haruspex.json.`);
  return `export const is${name} = (value) =>\n  ${checks.join(" &&\n  ")};\n`;
}

const written = ['const isObject = (value) => typeof value === "object" && value !== null && !Array.isArray(value);\n'];
for (const name of graph.dependenciesFirst) {
  if (graph.encodingsOf(name).has("json")) written.push(predicate(name, ["isObject(value)", ...fields(name)]));
}
for (const object of document.objects) {
  if (object.results === null) notes.push(`${object.name}: its results aren't known, so it has no function.`);
  for (const [i, result] of (object.results ?? []).entries()) {
    const name = `${object.name}Result${i + 1}`;
    if (result.encoding === "rowset") {
      notes.push(`${name}: a rowset, whose values arrive as the driver makes them, so it has no function.`);
      continue;
    }
    // An absent JSON result reads as null, and so does a missing one.
    const checked = all([check(result.type, "value", name), ...length("value", fewestItems(result), mostItems(result))]);
    written.push(predicate(name, [orNull(checked, "value", result.mayBeAbsent || result.mayBeMissing)]));
  }
}
// A note holds names from the database, and a name may hold a line break, after which the rest of it would be code.
const onOneLine = (note) => note.replace(/[\r\n\u2028\u2029]/g, (end) => `\\u${end.charCodeAt(0).toString(16).padStart(4, "0")}`);
const said = [...new Set(notes)].map((note) => `// - ${onOneLine(note)}\n`).join("");
process.stdout.write(`${said === "" ? "" : `// Not checked, or checked more loosely than the IR claims:\n${said}\n`}${written.join("\n")}`);
