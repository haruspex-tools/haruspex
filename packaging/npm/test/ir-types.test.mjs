// The IR package's generated files are what its script makes of the IR's schema, and the script says or names every rule.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { currentSchema, generated, typeName, types } from "../generate-ir.mjs";
import { keywords } from "../ir/lib/check.mjs";

for (const [file, text] of Object.entries(generated())) {
  test(`${path.basename(file)} is what the script makes of the schema`, () => {
    // As the snapshots are accepted (CONTRIBUTING.md).
    if (process.env.HARUSPEX_ACCEPT === "1") fs.writeFileSync(file, text);
    assert.equal(fs.readFileSync(file, "utf8"), text, `${file} isn't up to date: run node packaging/npm/generate-ir.mjs and check what changed.`);
  });
}

/** A document's schema with one property, and the definitions it refers to. */
const schema = (property, definitions = {}) => ({
  $id: "test",
  type: "object",
  additionalProperties: false,
  required: ["a"],
  properties: { a: property },
  $defs: definitions,
});

test("a keyword the script doesn't know stops it", () => {
  assert.throws(() => types(schema({ type: "string", format: "date" })), /format/);
  assert.throws(() => types(schema({ $ref: "#/$defs/b" }, { b: { type: "string", contentEncoding: "base64" } })), /contentEncoding/);
});

test("an object that says nothing of other properties stops it, since a type would claim it closed", () => {
  assert.throws(() => types(schema({ type: "object", properties: { b: { type: "string" } } })), /open to properties/);
});

test("a rule no type can say is named in the comment above it", () => {
  assert.match(types(schema({ type: "string", minLength: 1, pattern: "^a" })), /the reader also checks `minLength`, `pattern`/);
});

test("an object's alternatives are a union of what each adds", () => {
  const flag = {
    type: "object",
    additionalProperties: false,
    required: ["is"],
    properties: { is: { type: "boolean" }, why: { type: "string" } },
    anyOf: [
      { type: "object", properties: { is: { const: true }, why: true }, required: ["is", "why"] },
      { type: "object", properties: { is: { const: false } }, required: ["is"], not: { type: "object", required: ["why"] } },
    ],
  };
  const text = types(schema({ $ref: "#/$defs/flag" }, { flag }));
  assert.match(text, /\{ readonly "is": true; readonly "why": string \}/);
  assert.match(text, /\{ readonly "is": false; readonly "why"\?: never \}/);
});

/** Every schema within a schema, itself first. */
function* within(node) {
  if (typeof node !== "object" || node === null) return;
  yield node;
  for (const keyword of ["properties", "$defs", "dependentSchemas"]) for (const inner of Object.values(node[keyword] ?? {})) yield* within(inner);
  for (const keyword of ["items", "additionalProperties", "not", "if", "then", "else"]) yield* within(node[keyword]);
  for (const keyword of ["anyOf", "allOf"]) for (const inner of node[keyword] ?? []) yield* within(inner);
}

test("the reader checks every keyword the schema uses", () => {
  const { $schema: _, title: __, ...root } = currentSchema();
  const used = new Set([root, ...within(root)].flatMap((node) => Object.keys(node)));
  assert.deepEqual([...used].filter((keyword) => !keywords.has(keyword) && keyword !== "description"), []);
  assert.ok(used.size > 20);
});

test("a bound on a number that is no count is 0, which its digits alone decide", () => {
  for (const node of within(currentSchema())) {
    if (node.type !== "number") continue;
    for (const keyword of ["minimum", "maximum", "exclusiveMinimum"]) assert.ok(node[keyword] === undefined || node[keyword] === 0, JSON.stringify(node));
  }
});

test("the types have every property the schema lists, and say which may be left out", () => {
  const { $defs: definitions, ...root } = currentSchema();
  /** The properties of an object and of the objects written inside it, in order, as the types write them. */
  const listed = (node) =>
    Object.entries(node.properties ?? {}).flatMap(([name, property]) => [
      `"${name}"${(node.required ?? []).includes(name) ? "" : "?"}`,
      ...(property.type === "object" ? listed(property) : []),
    ]);
  const text = types(currentSchema());
  const declared = new Map([...text.matchAll(/^export type (\w+) = ([^]*?)^(?=\/\*\*|export|$(?![^]))/gm)].map(([, name, body]) => [name, [...body.matchAll(/^ +readonly ("[^"]+"\??):/gm)].map((match) => match[1])]));

  assert.deepEqual(declared.get("IrDocument"), listed(root));
  let compared = 0;
  for (const [name, definition] of Object.entries(definitions)) {
    const type = declared.get(typeName(name));
    // A definition no property refers to is a rule's own, such as a field's beside it, and has no type.
    if (type === undefined) {
      assert.ok(!text.includes(typeName(name)), name);
      continue;
    }
    assert.deepEqual(type, listed(definition), name);
    compared += type.length;
  }
  assert.ok(compared > 150, `${compared} properties compared`);
});
