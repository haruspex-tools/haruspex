// The IR package as npm would install it: what its tarball holds, that the example backend runs on it alone, and that the
// pages name it as it is named. npm pack runs for real; nothing is published.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { packIr } from "../pack-ir.mjs";
import { currentSchema } from "../generate-ir.mjs";
import { irManifest, irPackage } from "../packages.mjs";
import { publishOrder } from "../publish.mjs";

const repository = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..", "..");
const example = path.join(repository, "examples", "backend");
const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";

/** A project with the package installed from its tarball, and the example in it. */
let project;
let packed;

before(() => {
  project = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-ir-test-"));
  packed = packIr({ out: project, commit });
  const installed = path.join(project, "node_modules", ...irPackage.split("/"));
  fs.mkdirSync(installed, { recursive: true });
  const unpacked = spawnSync("tar", ["-xzf", path.basename(packed.tarball), "-C", path.relative(project, installed), "--strip-components=1"], { cwd: project, encoding: "utf8" });
  assert.equal(unpacked.status, 0, unpacked.stderr);
  for (const file of ["predicates.mjs", "conformance.mjs"]) fs.copyFileSync(path.join(example, file), path.join(project, file));
});

after(() => fs.rmSync(project, { recursive: true, force: true }));

test("the tarball holds the modules, the types and the licences, and nothing of the scripts that make them", () => {
  assert.deepEqual(
    packed.files.map((file) => file.path).sort(),
    [
      ...["LICENSE", "licenses/adventure-works.txt", "licenses/wide-world-importers.txt", "README.md", "api.d.mts", "conformance.d.mts", "conformance.mjs", "index.mjs", "lib/cases.d.mts", "package.json", "types.d.mts"],
      ...["cases", "check", "error", "excluded", "graph", "lost", "names", "parse", "read", "rows", "rules", "schema", "views", "walk"].map((name) => `lib/${name}.mjs`),
    ].sort(),
  );
  assert.equal(path.basename(packed.tarball), "haruspex.tools-ir-0.0.0-preview-250ced9c.tgz");
});

test("the kit's cases are every recorded file with its IR, as they are but for their layout, and stay small", async () => {
  const fixtures = path.join(repository, "tests", "fixtures");
  const recorded = fs.readdirSync(fixtures, { recursive: true }).filter((file) => file.endsWith(".rows.verified.json"));
  const { cases } = await import(pathToFileURL(path.join(project, "node_modules", ...irPackage.split("/"), "lib", "cases.mjs")).href);
  assert.ok(recorded.length > 300);
  const held = new Map(cases.map(({ ir, rows }) => [JSON.parse(rows).procedure, { ir, rows }]));
  assert.equal(held.size, recorded.length);
  for (const file of recorded) {
    const rows = fs.readFileSync(path.join(fixtures, file), "utf8");
    const ir = fs.readFileSync(path.join(fixtures, file.replace(".rows.", ".ir.")), "utf8");
    const packed = held.get(JSON.parse(rows).procedure);
    assert.deepEqual([JSON.parse(packed.rows), JSON.parse(packed.ir)], [JSON.parse(rows), JSON.parse(ir)], file);
    // JSON.parse rounds a number, so its digits are looked for as they are written.
    assert.deepEqual(packed.ir.match(/\d{16,}/g), ir.match(/\d{16,}/g), file);
    assert.deepEqual(packed.rows.match(/\d{16,}/g), rows.match(/\d{16,}/g), file);
  }
  assert.ok(fs.statSync(packed.tarball).size < 300_000, `${fs.statSync(packed.tarball).size} bytes`);
});

test("the licence of each database the kit's cases come from goes with them, as it is in the repository", () => {
  const fixtures = path.join(repository, "tests", "fixtures");
  const licensed = fs.readdirSync(fixtures).filter((name) => {
    const expected = path.join(fixtures, name, "expected");
    return fs.existsSync(path.join(fixtures, name, "license.txt")) && fs.existsSync(expected) && fs.readdirSync(expected).some((file) => file.endsWith(".rows.verified.json"));
  });
  const licenses = path.join(project, "node_modules", ...irPackage.split("/"), "licenses");
  assert.deepEqual(fs.readdirSync(licenses).sort(), licensed.map((name) => `${name}.txt`).sort());
  for (const name of licensed) assert.deepEqual(fs.readFileSync(path.join(licenses, `${name}.txt`)), fs.readFileSync(path.join(fixtures, name, "license.txt")), name);
  const page = fs.readFileSync(path.join(repository, "packaging", "npm", "ir", "README.md"), "utf8");
  for (const name of licensed) assert.ok(page.includes(`licenses/${name}.txt`), name);
});

test("the package depends on nothing and runs nothing when it is installed", () => {
  const manifest = irManifest("1.2.3");
  for (const key of ["dependencies", "optionalDependencies", "peerDependencies", "scripts", "bin"]) assert.equal(manifest[key], undefined, key);
});

test("the package's modules import nothing but each other", () => {
  const folder = path.join(repository, "packaging", "npm", "ir");
  for (const file of fs.readdirSync(folder, { recursive: true }).filter((name) => name.endsWith(".mjs"))) {
    const text = fs.readFileSync(path.join(folder, file), "utf8");
    for (const [, from] of text.matchAll(/^(?:import|export) .*from "([^"]+)"/gm)) assert.match(from, /^\.{1,2}\//, file);
  }
});

test("a release doesn't publish the package until publish.mjs is told of it", () => {
  assert.throws(() => publishOrder([{ name: irPackage, version: "1.2.3" }]), /not a haruspex package: @haruspex\.tools\/ir/);
});

test("the example writes, from the example application's IR, the module committed beside it", () => {
  const ir = path.join(repository, "examples", "greenhouse", "src", "db", "haruspex.ir.json");
  const run = spawnSync("node", ["predicates.mjs", ir], { cwd: project, encoding: "utf8" });
  assert.equal(run.status, 0, run.stderr);
  const committed = path.join(example, "greenhouse.mjs");
  if (process.env.HARUSPEX_ACCEPT === "1") fs.writeFileSync(committed, run.stdout);
  assert.equal(run.stdout, fs.readFileSync(committed, "utf8"));
});

test("the module it writes takes what the procedure can return and refuses what it can't", async () => {
  const { isGetPlantResult1: is } = await import(pathToFileURL(path.join(example, "greenhouse.mjs")).href);
  const plant = { id: 7, name: "Fern", kind: "fern", water_log: [{ watered_at: "2026-11-02T08:00:00", litres: 0.5 }] };
  const { water_log: _, ...unwatered } = plant;
  for (const value of [null, plant, unwatered, { ...plant, added: "later" }]) assert.ok(is(value), JSON.stringify(value));
  for (const value of [undefined, [plant], { ...plant, id: "7" }, { ...plant, id: 2 ** 31 }, { ...plant, name: null }, { ...plant, water_log: [] }, { ...plant, water_log: null }, { ...plant, water_log: [{ litres: 1 }] }]) {
    assert.ok(!is(value), JSON.stringify(value));
  }
});

test("the conformance kit passes the example, and its page shows what the report says", () => {
  const run = spawnSync("node", ["conformance.mjs"], { cwd: project, encoding: "utf8" });
  assert.equal(run.status, 0, run.stdout.slice(0, 4000) + run.stderr);
  const [, shown] = /```text\n(Passed[^`]+)```/.exec(fs.readFileSync(path.join(repository, "docs", "writing-a-backend.md"), "utf8"));
  assert.equal(run.stdout.slice(0, shown.length), shown);
});

/** What the example writes for a procedure whose one JSON result is a row of these fields, as text and as a module. */
async function written(name, fields) {
  const ir = path.join(project, `${name}.json`);
  // A document is labelled the oldest version that says all it does.
  const irVersion = fields.some(({ type }) => type.whole !== undefined || type.step !== undefined) ? "0.49" : "0.46";
  const text = {
    irVersion, source: { dialect: "tsql" }, unknowns: [], overrides: [], folds: {}, types: { Row: { kind: "object", fields } },
    objects: [{ id: "dbo.get_row", name: "GetRow", kind: "procedure", at: "a.sql:1:1", returnsCode: false, parameters: [], results: [{ encoding: "json", type: { ref: "Row" }, mayBeAbsent: false, mayBeMissing: false, cardinality: "one" }] }],
  };
  fs.writeFileSync(ir, JSON.stringify(text));
  const run = spawnSync("node", ["predicates.mjs", ir], { cwd: project, encoding: "utf8" });
  assert.equal(run.status, 0, run.stderr);
  const file = path.join(project, `${name}.mjs`);
  fs.writeFileSync(file, run.stdout);
  return { text: run.stdout, is: (await import(pathToFileURL(file).href)).isGetRowResult1 };
}
const fieldOf = (type, name = "value", rest = {}) => ({ name, type, presence: "always", nullable: false, ...rest });

test("a column's name can't write code into the module", async () => {
  for (const [i, end] of ["\n", "\r", "\u2028", "\u2029"].entries()) {
    const name = `note${end}globalThis.ran = true; //`;
    const { text, is } = await written(`hostile${i}`, [fieldOf({ kind: "uuid" }, name)]);
    assert.equal(globalThis.ran, undefined);
    assert.ok(is({ [name]: "x" }) && !is({ [name]: 1 }));
    assert.match(text, /^\/\/ - Row\["note\\/m);
    const imported = await written(`imported${i}`, [fieldOf({ kind: "import", name, from: "./own" })]);
    assert.equal(globalThis.ran, undefined);
    assert.match(imported.text, /own type note\\/);
  }
});

test("a null is refused under a key that is left out when its value is null", async () => {
  const { is } = await written("omitted", [fieldOf({ kind: "boolean" }, "value", { presence: "omitted-when-null", nullable: true, nullableBecause: [{ rule: "nullable-column", at: "a.sql:1:1" }] })]);
  assert.ok(is({}) && is({ value: true }) && !is({ value: null }));
});

// Each fact a scalar can hold, with what the example does with it: values it takes and refuses, or the note it writes. A property
// the format gains fails the test below until the example does one or the other.
const from = { type: "x" };
const bound = (value, inclusive = true) => ({ value, inclusive, from });
const facts = [
  { fact: "kind", type: { kind: "string" }, takes: ["a"], refuses: [1] },
  ...["date", "time", "datetime", "uuid", "bytes", "xml"].map((kind) => ({ fact: "kind", type: { kind }, takes: ["a"], refuses: [1], note: new RegExp(`value: ${kind}, checked only as a string`) })),
  { fact: "format", type: { kind: "number", format: "int32" }, takes: [1], refuses: [1.5], note: /the range of int32 isn't checked/ },
  { fact: "format", type: { kind: "datetime", format: "offset" }, takes: ["a"], refuses: [1], note: /datetime \(offset\), checked only/ },
  { fact: "length", type: { kind: "string", length: { value: 2, unit: "utf16", from } }, takes: ["ab"], refuses: ["a", "abc"] },
  { fact: "maxLength", type: { kind: "string", maxLength: { value: 2, unit: "utf16", from } }, takes: ["ab"], refuses: ["abc", "a😀"] },
  { fact: "maxLength", type: { kind: "string", maxLength: { value: 2, unit: "code-points", from } }, takes: ["a😀"], refuses: ["abc"] },
  { fact: "maxLength", type: { kind: "string", maxLength: { value: 2, unit: "bytes", from } }, takes: ["abc"], refuses: [1], note: /its length of 2 bytes isn't checked/ },
  { fact: "minLength", type: { kind: "string", minLength: { value: 2, from } }, takes: ["😀"], refuses: ["a"] },
  { fact: "minLength", type: { kind: "string", minLength: { value: 2, unit: "code-points", from } }, takes: ["a😀"], refuses: ["😀"] },
  { fact: "digits", type: { kind: "number", digits: { precision: 5, scale: 2, from } }, takes: [1.25], refuses: ["1"], note: /at most 5 digits, 2 of them after the point, isn't checked/ },
  { fact: "digits", type: { kind: "number", digits: { precision: 5, scale: 0, from } }, takes: [1], refuses: [1.5], note: /at most 5 digits/ },
  { fact: "min", type: { kind: "number", min: bound(1) }, takes: [1], refuses: [0] },
  { fact: "max", type: { kind: "number", max: bound(1, false) }, takes: [1], refuses: [2], note: /exclusive bound/ },
  { fact: "values", type: { kind: "string", values: { items: ["a", "b"], match: "exact", from: [from] } }, takes: ["a"], refuses: ["A"] },
  { fact: "values", type: { kind: "string", values: { items: ["a", "b"], match: "collation", from: [from] } }, takes: ["A"], refuses: [1], note: /value set isn't checked/ },
  { fact: "whole", type: { kind: "number", whole: { from } }, takes: [1], refuses: [1.5] },
  { fact: "step", type: { kind: "number", step: { value: 5, from } }, takes: [1], refuses: ["1"], note: /a multiple of 5 isn't checked/ },
];

test("the example checks each fact of a scalar or says in the module that it doesn't", async () => {
  for (const [i, { type, takes, refuses, note }] of facts.entries()) {
    const { text, is } = await written(`fact${i}`, [fieldOf(type)]);
    const what = JSON.stringify(type);
    for (const value of takes) assert.ok(is({ value }), `${what} takes ${value}`);
    for (const value of refuses) assert.ok(!is({ value }), `${what} refuses ${value}`);
    if (note === undefined) assert.doesNotMatch(text, /^\/\/ - Row/m, what);
    else assert.match(text, note, what);
  }
  const newest = currentSchema();
  // sql is the server's own name of the type, and claims nothing of the value that the rest doesn't.
  const held = Object.keys(newest.$defs.scalar.properties).filter((name) => name !== "sql");
  assert.deepEqual(held.filter((name) => !facts.some(({ fact }) => fact === name)), []);
});

test("the pages and the example name the package as it is named", () => {
  for (const page of ["docs/writing-a-backend.md", "packaging/npm/ir/README.md", "packaging/npm/README.md", "examples/backend/predicates.mjs", "examples/backend/conformance.mjs"]) {
    const named = [...fs.readFileSync(path.join(repository, page), "utf8").matchAll(/@haruspex\.tools\/ir[\w-]*/g)].map((match) => match[0]);
    assert.ok(named.length > 0, page);
    for (const name of named) assert.equal(name, irPackage, page);
  }
});
