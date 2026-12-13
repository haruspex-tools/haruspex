// Writes what the IR package takes from the IR's JSON Schema: its types (ir/types.d.mts) and the schema its reader checks a
// document against (ir/lib/schema.mjs). Both are committed, and a test fails when either isn't what this writes
// (packaging/npm/test/ir-types.test.mjs), so the package can't drift from the format. Why the types are generated, and what
// a type leaves to the reader: docs/decisions/0206-a-backend-in-any-language-reads-the-ir-through-a-package.md.
//
//   node packaging/npm/generate-ir.mjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const schemas = path.join(here, "..", "..", "schemas", "ir");

/**
 * What a TypeScript type can't say, or not where it stands: each is left wider in the type, named in its comment, and
 * checked by the reader.
 */
const unsaid = [
  "allOf",
  "dependentRequired",
  "dependentSchemas",
  "exclusiveMinimum",
  "if",
  "maximum",
  "maxProperties",
  "minimum",
  "minItems",
  "minLength",
  "minProperties",
  "not",
  "pattern",
  "then",
  "uniqueItems",
];
const said = ["$ref", "additionalProperties", "anyOf", "const", "description", "enum", "items", "properties", "required", "type"];

/** The newest schema in schemas/ir, by version: the one whose reader reads every version the package reads. */
export function currentSchema() {
  const versions = fs
    .readdirSync(schemas)
    .map((file) => /^(\d+)\.(\d+)\.schema\.json$/.exec(file))
    .filter((match) => match !== null)
    .sort((a, b) => Number(a[1]) - Number(b[1]) || Number(a[2]) - Number(b[2]));
  return JSON.parse(fs.readFileSync(path.join(schemas, versions.at(-1)[0]), "utf8"));
}

/** The name of a definition's type: `IrField` for `field`. */
export const typeName = (definition) => `Ir${definition[0].toUpperCase()}${definition.slice(1)}`;

const literal = (value) => JSON.stringify(value);
const indent = (text) => text.replaceAll(/^(?=.)/gm, "  ");

/** A doc comment of `text`, wrapped, or nothing. */
function comment(text) {
  if (text === "") return "";
  const lines = [];
  for (const paragraph of text.split("\n")) {
    let line = "";
    for (const word of paragraph.replaceAll("*/", "* /").split(" ")) {
      if (line !== "" && line.length + word.length > 110) {
        lines.push(line);
        line = "";
      }
      line += line === "" ? word : ` ${word}`;
    }
    lines.push(line);
  }
  return lines.length === 1 ? `/** ${lines[0]} */\n` : `/**\n${lines.map((line) => ` * ${line}\n`).join("")} */\n`;
}

/** The description of a schema, and what its type leaves to the reader. */
function documentation(schema, extra = []) {
  const left = [...Object.keys(schema).filter((keyword) => unsaid.includes(keyword)), ...extra].sort();
  const checked = left.length === 0 ? "" : `Wider than the format: the reader also checks ${left.map((k) => `\`${k}\``).join(", ")}.`;
  return comment([schema.description ?? "", checked].filter((text) => text !== "").join("\n"));
}

/**
 * The types of a schema, as the text of a module. A keyword this script doesn't know stops it: a rule of a new kind is
 * never left out unnoticed.
 */
export function types(schema) {
  const pending = [];
  const seen = new Set();

  const refuseUnknownKeywords = (node, at) => {
    for (const keyword of Object.keys(node)) {
      if (!said.includes(keyword) && !unsaid.includes(keyword)) {
        throw new Error(`${at} uses the keyword ${keyword}, which generate-ir.mjs doesn't know: say it in the types, or list it as unsaid.`);
      }
    }
  };

  const referenced = (reference) => {
    const name = reference.slice("#/$defs/".length);
    if (!seen.has(name)) {
      seen.add(name);
      pending.push(name);
    }
    return typeName(name);
  };

  /** The type of a schema, and the keywords of its own that the comment above it should name as left to the reader. */
  const type = (node, at) => {
    refuseUnknownKeywords(node, at);
    if (node.$ref !== undefined) return referenced(node.$ref);
    if ("const" in node) return literal(node.const);
    if (node.enum !== undefined) return node.enum.map(literal).join(" | ");
    if (node.type === "object") return object(node, at);
    if (node.anyOf !== undefined) return [...new Set(node.anyOf.map((option, i) => type(option, `${at}/anyOf/${i}`)))].join(" | ");
    switch (node.type) {
      case "string":
      case "boolean":
      case "null":
        return node.type;
      case "integer":
        return "number";
      case "number":
        return "IrNumber";
      case "array":
        return `ReadonlyArray<${type(node.items, `${at}/items`)}>`;
      default:
        throw new Error(`${at} has the type ${literal(node.type)}, which generate-ir.mjs doesn't know.`);
    }
  };

  const property = (name, node, required, at) =>
    `${documentation(node)}readonly ${literal(name)}${required ? "" : "?"}: ${type(node, at)};\n`;

  const object = (node, at) => {
    if (node.properties === undefined) {
      if (typeof node.additionalProperties !== "object") throw new Error(`${at} is an object that says nothing of its properties.`);
      return `{\n  readonly [key: string]: ${type(node.additionalProperties, `${at}/additionalProperties`)};\n}`;
    }
    if (node.additionalProperties !== false) throw new Error(`${at} is an object open to properties it doesn't list.`);
    const required = node.required ?? [];
    const body = Object.entries(node.properties).map(([name, value]) => property(name, value, required.includes(name), `${at}/${name}`));
    const variants = node.anyOf === undefined ? null : alternatives(node, at);
    return `{\n${indent(body.join(""))}}${variants === null ? "" : ` & (\n${indent(variants.map((v) => `| ${v}\n`).join(""))})`}`;
  };

  /**
   * An object's `anyOf` as a union of what each alternative adds: a property's one value, a property it requires, or one it
   * refuses. Null when an alternative says more than that, and the type stays wider.
   */
  const alternatives = (node, at) => {
    const variants = node.anyOf.map((option) => {
      if (Object.keys(option).some((keyword) => !["type", "properties", "required", "not"].includes(keyword))) return null;
      const lines = [];
      for (const [name, value] of Object.entries(option.properties ?? {})) {
        const own = node.properties[name];
        if (own === undefined) return null;
        const optional = (option.required ?? []).includes(name) ? "" : "?";
        if (value === true) lines.push(`readonly ${literal(name)}${optional}: ${type(own, `${at}/${name}`)}`);
        else if (Object.keys(value).join() === "const") lines.push(`readonly ${literal(name)}${optional}: ${literal(value.const)}`);
        else if (Object.keys(value).join() === "not" && own.enum !== undefined && "const" in value.not)
          lines.push(`readonly ${literal(name)}${optional}: ${own.enum.filter((e) => e !== value.not.const).map(literal).join(" | ")}`);
        else return null;
      }
      for (const refused of refusedProperties(option.not)) lines.push(`readonly ${literal(refused)}?: never`);
      return `{ ${lines.join("; ")} }`;
    });
    return variants.includes(null) ? null : variants;
  };

  /** The properties a `not` refuses when it refuses nothing else: one that is required, or any of several. */
  const refusedProperties = (not) => {
    if (not === undefined) return [];
    if (not.anyOf !== undefined) return not.anyOf.flatMap(refusedProperties);
    if (not.required?.length !== 1) throw new Error(`generate-ir.mjs can't read the rule ${literal(not)}.`);
    return not.required;
  };

  const declaration = (name, node, at) => {
    const left = node.type === "object" && node.anyOf !== undefined && alternatives(node, at) === null ? ["anyOf"] : [];
    return `${documentation(node, left)}export type ${name} = ${type(node, at)};\n`;
  };

  const { $schema: _, $id: id, title: __, $defs: definitions, ...root } = schema;
  const declarations = [declaration("IrDocument", root, "#")];
  for (let name = pending.shift(); name !== undefined; name = pending.shift()) {
    declarations.push(declaration(typeName(name), definitions[name], `#/$defs/${name}`));
  }
  return [
    `// Written by packaging/npm/generate-ir.mjs from ${id}. Don't edit it.\n`,
    "/**\n * A number the IR gives as a fact about a value (a bound, a step, a member of a value set), as its exact decimal text. A\n" +
      " * JavaScript number can't hold every one: 99999999999999999999999999999999999999, the most a decimal(38, 0) holds, becomes the\n" +
      " * double below it, and a check written with those digits would refuse a value the server may return.\n */\n" +
      "export type IrNumber = {\n  readonly text: string;\n};\n",
    ...declarations,
  ].join("\n");
}

/** The schema as the reader takes it: every rule, without the descriptions, which are in the types. */
export function rules(schema) {
  const stripped = (node) => {
    if (Array.isArray(node)) return node.map(stripped);
    if (node === null || typeof node !== "object") return node;
    return Object.fromEntries(
      Object.entries(node)
        .filter(([key, value]) => !(key === "description" && typeof value === "string"))
        .map(([key, value]) => [key, stripped(value)]),
    );
  };
  const { $schema: _, title: __, ...kept } = stripped(schema);
  return (
    `// Written by packaging/npm/generate-ir.mjs from ${schema.$id}. Don't edit it.\n` +
    `/** @type {import("./check.mjs").Schema} */\nexport const schema = /** @type {any} */ (${JSON.stringify(kept, null, 1)});\n`
  );
}

/** The files this writes, by path, with what each should hold. */
export function generated() {
  const schema = currentSchema();
  return {
    [path.join(here, "ir", "types.d.mts")]: types(schema),
    [path.join(here, "ir", "lib", "schema.mjs")]: rules(schema),
  };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  for (const [file, text] of Object.entries(generated())) fs.writeFileSync(file, text);
}
