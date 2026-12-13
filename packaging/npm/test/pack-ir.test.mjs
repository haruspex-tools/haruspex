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
  fs.copyFileSync(path.join(example, "predicates.mjs"), path.join(project, "predicates.mjs"));
});

after(() => fs.rmSync(project, { recursive: true, force: true }));

test("the tarball holds the modules, the types and the licence, and nothing of the scripts that make them", () => {
  assert.deepEqual(
    packed.files.map((file) => file.path).sort(),
    ["LICENSE", "README.md", "api.d.mts", "index.mjs", ...["check", "error", "graph", "names", "parse", "read", "rows", "rules", "schema", "walk"].map((name) => `lib/${name}.mjs`), "package.json", "types.d.mts"].sort(),
  );
  assert.equal(path.basename(packed.tarball), "haruspex.tools-ir-0.0.0-preview-250ced9c.tgz");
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
  for (const value of [undefined, [plant], { ...plant, id: "7" }, { ...plant, id: 2 ** 31 }, { ...plant, name: null }, { ...plant, water_log: [] }, { ...plant, water_log: [{ litres: 1 }] }]) {
    assert.ok(!is(value), JSON.stringify(value));
  }
});

test("the pages and the example name the package as it is named", () => {
  for (const page of ["docs/writing-a-backend.md", "packaging/npm/ir/README.md", "packaging/npm/README.md", "examples/backend/predicates.mjs"]) {
    const named = [...fs.readFileSync(path.join(repository, page), "utf8").matchAll(/@haruspex\.tools\/ir[\w-]*/g)].map((match) => match[0]);
    assert.ok(named.length > 0, page);
    for (const name of named) assert.equal(name, irPackage, page);
  }
});
