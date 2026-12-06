// The publish script over tarballs the pack script made, with npm replaced by a stand-in that records each call and answers
// as the registry would. Nothing reaches the registry.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { createRequire } from "node:module";
import { committed } from "../licenses.mjs";
import { pack } from "../pack.mjs";
import { publish, publishOrder } from "../publish.mjs";

const require = createRequire(import.meta.url);
const { platforms } = require("../haruspex/lib/launcher.js");

const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";
let root;
let tarballs;

/** A folder of release tarballs at 0.1.0, packed by the pack script from stand-in binaries that say that version. */
function packRelease() {
  const binaries = path.join(root, "binaries");
  for (const p of platforms) {
    const artifact = path.join(binaries, `haruspex-${p.rid}`);
    fs.mkdirSync(artifact, { recursive: true });
    fs.writeFileSync(path.join(artifact, p.binary), `stand-in\0.0.1.0+${commit}\0`);
    fs.writeFileSync(path.join(artifact, "LICENSE"), "stand-in\n");
    const licences = path.join(artifact, "licenses");
    for (const folder of [`Microsoft.NETCore.App.Runtime.NativeAOT.${p.rid}.10.0.15`]) {
      fs.mkdirSync(path.join(licences, folder), { recursive: true });
      fs.writeFileSync(path.join(licences, folder, "LICENSE.TXT"), "stand-in\n");
      fs.writeFileSync(path.join(licences, folder, "THIRD-PARTY-NOTICES.TXT"), "stand-in\n");
    }
    const compiler = path.join(licences, `runtime.${p.rid}.Microsoft.DotNet.ILCompiler.10.0.15`);
    fs.mkdirSync(compiler, { recursive: true });
    fs.writeFileSync(path.join(compiler, "THIRD-PARTY-NOTICES.TXT"), "stand-in\n");
    fs.cpSync(committed, licences, { recursive: true, filter: (source) => path.basename(source) !== "README.md" });
  }
  const out = path.join(root, "tarballs");
  // On Windows the pack script packs only the Windows binary; the publish script runs on Linux, so its tests need them all.
  if (process.platform === "win32") return null;
  pack({ binaries, out, commit, release: "0.1.0" });
  return out;
}

before(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-publish-"));
  tarballs = packRelease();
});

after(() => fs.rmSync(root, { recursive: true, force: true }));

const integrity = (file) => `sha512-${crypto.createHash("sha512").update(fs.readFileSync(file)).digest("base64")}`;

/**
 * A stand-in for npm: `published` maps a name@version already on the registry to its tarball's integrity. It answers
 * `npm view` as npm does (exit 1 with E404 in its JSON error for a version that isn't there) and records every call.
 */
function registry(published = {}, { failOn } = {}) {
  const calls = [];
  const npm = (args) => {
    calls.push(args);
    if (args[0] === "view") {
      const known = published[args[1]];
      return known
        ? { status: 0, stdout: JSON.stringify(known), stderr: "" }
        : { status: 1, stdout: JSON.stringify({ error: { code: "E404", summary: "Not Found" } }), stderr: "npm error code E404" };
    }
    if (args[0] === "publish" && failOn && args[1].includes(failOn)) return { status: 1, stdout: "", stderr: "npm error E503" };
    return { status: 0, stdout: "", stderr: "" };
  };
  return { npm, calls, published: () => calls.filter((c) => c[0] === "publish").map((c) => path.basename(c[1])) };
}

test("publishes every platform package before haruspex, so it never names a package that isn't there", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  const npm = registry();
  publish({ tarballs, npm: npm.npm, log: () => {} });
  const order = npm.published();
  assert.equal(order.length, platforms.length + 1);
  assert.equal(order.at(-1), "haruspex-0.1.0.tgz");
  assert.deepEqual(
    order.slice(0, -1).sort(),
    platforms.map((p) => `haruspex.tools-${p.os}-${p.cpu}-0.1.0.tgz`).sort(),
  );
});

test("each package is published public and with provenance", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  const npm = registry();
  publish({ tarballs, npm: npm.npm, log: () => {} });
  for (const call of npm.calls.filter((c) => c[0] === "publish")) {
    assert.ok(call.includes("--access") && call[call.indexOf("--access") + 1] === "public", call.join(" "));
    assert.ok(call.includes("--provenance"), call.join(" "));
    assert.ok(!call.includes("--dry-run"), call.join(" "));
  }
});

test("a dry run asks npm for a dry run of every package, in the same order, and without provenance", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  // Provenance needs the run's OIDC token, which a dry run is never given.
  const npm = registry();
  publish({ tarballs, npm: npm.npm, dryRun: true, log: () => {} });
  const calls = npm.calls.filter((c) => c[0] === "publish");
  assert.equal(calls.length, platforms.length + 1);
  assert.equal(path.basename(calls.at(-1)[1]), "haruspex-0.1.0.tgz");
  for (const call of calls) {
    assert.ok(call.includes("--dry-run"), call.join(" "));
    assert.ok(!call.includes("--provenance"), call.join(" "));
  }
});

test("a rerun skips each package already published from the same tarball", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  // As after a run that published two platform packages and then failed.
  const done = platforms.slice(0, 2).map((p) => [`${p.packageName}@0.1.0`, `haruspex.tools-${p.os}-${p.cpu}-0.1.0.tgz`]);
  const npm = registry(Object.fromEntries(done.map(([spec, file]) => [spec, integrity(path.join(tarballs, file))])));
  const log = [];
  publish({ tarballs, npm: npm.npm, log: (line) => log.push(line) });
  const order = npm.published();
  assert.equal(order.length, platforms.length + 1 - done.length);
  for (const [, file] of done) assert.ok(!order.includes(file), file);
  assert.equal(order.at(-1), "haruspex-0.1.0.tgz");
  for (const [spec] of done) assert.ok(log.some((line) => line.includes(spec) && /already/.test(line)), spec);
});

test("refuses a version already published from another tarball, before publishing anything", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  const other = `sha512-${Buffer.alloc(64).toString("base64")}`;
  const npm = registry({ "@haruspex.tools/win32-x64@0.1.0": other });
  assert.throws(() => publish({ tarballs, npm: npm.npm, log: () => {} }), /@haruspex\.tools\/win32-x64@0\.1\.0.*another tarball/s);
  assert.deepEqual(npm.published(), []);
});

test("stops at the first package npm fails to publish, so haruspex isn't published after a missing platform", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  const npm = registry({}, { failOn: "linux-arm64" });
  assert.throws(() => publish({ tarballs, npm: npm.npm, log: () => {} }), /linux-arm64/);
  assert.ok(!npm.published().includes("haruspex-0.1.0.tgz"));
});

test("a registry error other than not found stops the run", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  const npm = (args) =>
    args[0] === "view"
      ? { status: 1, stdout: JSON.stringify({ error: { code: "E500" } }), stderr: "npm error code E500" }
      : { status: 0, stdout: "", stderr: "" };
  assert.throws(() => publish({ tarballs, npm, log: () => {} }), /E500/);
});

test("the order puts haruspex after every platform package, whatever order the files are found in", () => {
  const files = [
    { name: "haruspex", version: "0.1.0" },
    ...platforms.map((p) => ({ name: p.packageName, version: "0.1.0" })),
  ];
  for (const shuffled of [files, [...files].reverse()]) {
    const order = publishOrder(shuffled);
    assert.equal(order.at(-1).name, "haruspex");
    assert.equal(order.length, files.length);
  }
});

test("the order refuses a set that lacks a platform package, or haruspex, or mixes versions", () => {
  const all = [{ name: "haruspex", version: "0.1.0" }, ...platforms.map((p) => ({ name: p.packageName, version: "0.1.0" }))];
  assert.throws(() => publishOrder(all.filter((f) => f.name !== "@haruspex.tools/darwin-x64")), /darwin-x64/);
  assert.throws(() => publishOrder(all.filter((f) => f.name !== "haruspex")), /haruspex/);
  assert.throws(
    () => publishOrder(all.map((f) => (f.name === "@haruspex.tools/linux-x64" ? { ...f, version: "0.1.1" } : f))),
    /one version/,
  );
  assert.throws(() => publishOrder([...all, { name: "left-pad", version: "0.1.0" }]), /left-pad/);
});

test("the order refuses a preview's packages, which are never published", () => {
  const preview = "0.0.0-preview-250ced9c";
  assert.throws(
    () => publishOrder([{ name: "haruspex", version: preview }, ...platforms.map((p) => ({ name: p.packageName, version: preview }))]),
    /major\.minor\.patch/,
  );
});

test("gives npm each tarball's absolute path, which npm can't take for a GitHub repository", (t) => {
  if (!tarballs) return t.skip("the release's tarballs are packed on Linux or macOS");
  // npm reads npm/haruspex-0.1.0.tgz as the repository npm/haruspex-0.1.0.tgz on GitHub.
  const npm = registry();
  const relative = path.relative(process.cwd(), tarballs);
  publish({ tarballs: relative, npm: npm.npm, log: () => {} });
  for (const call of npm.calls.filter((c) => c[0] === "publish")) assert.ok(path.isAbsolute(call[1]), call[1]);
});
