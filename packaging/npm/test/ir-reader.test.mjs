// The IR package's reader and helpers on documents written here: what JSON.parse would lose, what a refusal says, and the
// helpers' cases the fixtures don't all hold. That it gives haruspex's own verdict is held by IrPackageReaderTests, in C#.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import * as ir from "../ir/index.mjs";

const declarations = fs.readFileSync(path.join(path.dirname(fileURLToPath(import.meta.url)), "..", "ir", "api.d.mts"), "utf8");

/** A document of one type, `Row`, with these fields, as text. */
const documentOf = (fields, { version = "0.46", results = "[]" } = {}) =>
  `{"irVersion":"${version}","source":{"dialect":"tsql"},"objects":[{"id":"GetRow","name":"dbo.get_row","kind":"procedure","at":"a.sql:1:1",` +
  `"returnsCode":false,"parameters":[],"results":${results}}],"types":{"Row":{"kind":"object","fields":[${fields}]}},"unknowns":[],"overrides":[],"folds":{}}`;
const field = (name, type) => `{"name":${JSON.stringify(name)},"type":${type},"presence":"always","nullable":false}`;
const typeOf = (text) => ir.readIr(text).types.Row.fields[0].type;

/** The path and the message a text is refused with. */
function refusal(text) {
  try {
    ir.readIr(text);
  } catch (error) {
    assert.ok(error instanceof ir.IrFormatError, error.stack);
    assert.ok(error.message.startsWith(`${error.path} `));
    return error;
  }
  return assert.fail("It was read.");
}

test("the module exports what its declarations declare", () => {
  const declared = [...declarations.matchAll(/^export declare (?:function|const|class) (\w+)/gm)].map((match) => match[1]);
  assert.deepEqual(Object.keys(ir).sort(), declared.sort());
});

test("a bound keeps the digits that JSON.parse rounds", () => {
  const most = "9".repeat(38);
  const number = `{"kind":"number","max":{"value":${most},"inclusive":true,"from":{"type":"decimal(38, 0)"}}}`;
  assert.notEqual(BigInt(JSON.parse(number).max.value), BigInt(most));
  assert.deepEqual(typeOf(documentOf(field("n", number))).max.value, { text: most });
});

test("a bound keeps its sign and its last zeros, and a count is a number", () => {
  const number = `{"kind":"number","digits":{"precision":5,"scale":2,"from":{"type":"decimal(5, 2)"}},"min":{"value":-999.90,"inclusive":true,"from":{"type":"decimal(5, 2)"}}}`;
  const { digits, min } = typeOf(documentOf(field("n", number)));
  assert.deepEqual(min.value, { text: "-999.90" });
  assert.deepEqual([digits.precision, digits.scale], [5, 2]);
});

test("a key named __proto__ is a key", () => {
  const folded = '{"kind":"string","values":{"match":"canonical","items":["a"],"from":[{"check":"a.sql:1:1"}],"fold":"__proto__"}}';
  const document = ir.readIr(documentOf(field("id", folded)).replace('"folds":{}', '"folds":{"__proto__":{"ignored":"","classes":{"__proto__":"a"}}}'));
  assert.deepEqual(Object.keys(document.folds), ["__proto__"]);
  assert.equal(Object.getPrototypeOf(document.folds), Object.prototype);
});

test("a name every object inherits names no type", () => {
  assert.equal(refusal(documentOf(field("a", '{"ref":"toString"}'))).path, "$.types.Row.fields[0].type.ref");
  assert.throws(() => ir.typeNamed(ir.readIr(documentOf(field("a", '{"kind":"boolean"}'))), "toString"), RangeError);
});

test("a refusal says where the document is wrong, in the node it is nearest to", () => {
  const wrong = (type) => refusal(documentOf(field("a", type)));
  assert.match(wrong('{"kind":"array","items":{"kind":"boolean"},"length":3}').message, /^\$\.types\.Row\.fields\[0\]\.type\.length is not a property the format has here/);
  assert.match(wrong('{"kind":"array","items":{"kind":"sometimes"}}').message, /^\$\.types\.Row\.fields\[0\]\.type\.items\.kind is "sometimes", which is not one of "string", .*"array", .*"unknown"\.$/);
  assert.match(wrong('{"kind":"union","variants":[{"kind":"boolean"}]}').message, /^\$\.types\.Row\.fields\[0\]\.type\.variants has fewer than 2 items/);
  assert.match(wrong('{"ref":5}').message, /^\$\.types\.Row\.fields\[0\]\.type\.ref must be a string/);
  assert.match(wrong('{"kind":"boolean","kind":"boolean"}').message, /^\$\.types\.Row\.fields\[0\]\.type\.kind appears twice/);
});

test("text that isn't JSON is refused where it stops being JSON", () => {
  for (const [text, where] of [
    ["", "line 1, column 1"],
    ["﻿{}", "line 1, column 1"],
    ['{\n  "a": 1,\n}', "line 3, column 1"],
    ["{} {}", "line 1, column 4"],
    ["[01]", "line 1, column 3"],
    ["[1.]", "line 1, column 3"],
    ['["\t"]', "line 1, column 2"],
    ['["\\x"]', "line 1, column 2"],
    ["{'a': 1}", "line 1, column 2"],
    ["[NaN]", "line 1, column 2"],
    ["[true", "line 1, column 6"],
  ]) {
    assert.match(refusal(text).message, new RegExp(`^\\$ is not JSON at ${where}:`), JSON.stringify(text));
    assert.throws(() => JSON.parse(text), SyntaxError, JSON.stringify(text));
  }
});

test("half of a surrogate pair is refused in a value and in a key", () => {
  assert.equal(refusal(documentOf(field("a", '{"kind":"import","name":"\\ud800","from":"x"}'))).path, "$.types.Row.fields[0].type.name");
  assert.equal(refusal(documentOf(field("a", '{"kind":"boolean","\\ud800":1}'))).path, "$.types.Row.fields[0].type");
});

test("a document nested to the limit is read, and a deeper one refused in words", () => {
  const nested = (depth) => documentOf(field("a", '{"kind":"array","items":'.repeat(depth) + '{"kind":"boolean"}' + "}".repeat(depth)));
  // The document, its types, the type, its fields and the field are five levels, and the boolean one.
  assert.equal(ir.readIr(nested(494)).types.Row.fields[0].type.kind, "array");
  assert.match(refusal(nested(495)).message, /nests deeper than 500/);
});

test("a file's version is told without reading the rest", () => {
  assert.equal(ir.versionOf('{"irVersion":"7.0","kind":"another"}'), "7.0");
  for (const text of ["", "[]", "5", "null", "{}", '{"irVersion":1}', '{"irVersion":"\\ud800"}']) assert.equal(ir.versionOf(text), null, text);
});

test("the versions read can't be changed by a caller", () => {
  assert.deepEqual(ir.readableVersions, ["0.46", "0.47", "0.48", "0.49"]);
  assert.throws(() => ir.readableVersions.push("0.50"), TypeError);
});

test("the columns without a name come under one key, as the driver gives them", () => {
  const rows = (first) =>
    ir.rowFields({
      kind: "object",
      fields: [
        { name: "id", type: { kind: "number" }, presence: "always", nullable: false },
        { unnamed: true, type: { kind: "string" }, presence: "always", ...first },
        { unnamed: true, type: { kind: "boolean" }, presence: "always", nullable: true, nullableBecause: [{ rule: "declared", at: "a.sql:1:1" }] },
      ],
    });

  const [, known, ...none] = rows({ nullable: false });
  assert.equal(none.length, 0);
  assert.deepEqual([known.name, known.type.kind, known.type.items.map((item) => item.nullable)], ["", "tuple", [false, true]]);
  assert.deepEqual(rows({ nullable: true, nullableBecause: [{ rule: "declared", at: "a.sql:1:1" }] })[1].type, { kind: "unknown", reason: "unnamed-column" });
});
