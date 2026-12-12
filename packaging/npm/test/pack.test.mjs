// The pack script over stand-in binaries: what each package declares, what each tarball holds, and what it refuses.
// npm pack runs for real, so the tarballs are the ones npm would install; nothing is installed or published.
import { test, before, after } from "node:test";
import { spawnSync } from "node:child_process";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";
import { committed } from "../licenses.mjs";
import { pack } from "../pack.mjs";
import { leastValibot, leastZod, mainManifest, platformManifest, stageMain } from "../packages.mjs";
import { previewVersion } from "../version.mjs";

const require = createRequire(import.meta.url);
const { platforms } = require("../haruspex/lib/launcher.js");

const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";
const version = "0.0.0-preview-250ced9c";

let root;

/** The licence files a native artifact holds beside its binary, as the publish lays them out, for a platform. */
function licenseFiles(rid) {
  return ["LICENSE", ...stagedLicenses(rid)];
}

/** The files under `licenses/` in an artifact for `rid`: the .NET runtime's and compiler's, then the committed ones. */
function stagedLicenses(rid) {
  const committedFiles = fs
    .readdirSync(committed, { withFileTypes: true })
    .filter((e) => e.isDirectory())
    .flatMap((e) => fs.readdirSync(path.join(committed, e.name)).map((file) => `licenses/${e.name}/${file}`));
  return [
    `licenses/Microsoft.NETCore.App.Runtime.NativeAOT.${rid}.10.0.15/LICENSE.TXT`,
    `licenses/Microsoft.NETCore.App.Runtime.NativeAOT.${rid}.10.0.15/THIRD-PARTY-NOTICES.TXT`,
    `licenses/runtime.${rid}.Microsoft.DotNet.ILCompiler.10.0.15/THIRD-PARTY-NOTICES.TXT`,
    ...committedFiles,
  ];
}

/**
 * A folder of stand-in binaries laid out as CI's artifacts download: haruspex-<rid>/<binary>, with the licences the publish
 * puts beside it (stand-ins for the .NET ones, the committed ones as they are) unless `licensed` is false.
 */
function binaries(name, builtFrom = commit, rids = platforms.map((p) => p.rid), licensed = true, version = previewVersion(builtFrom)) {
  const folder = path.join(root, name);
  for (const p of platforms.filter((q) => rids.includes(q.rid))) {
    const artifact = path.join(folder, `haruspex-${p.rid}`);
    fs.mkdirSync(artifact, { recursive: true });
    // The binaries' own version string is the packages' version and +<commit> (InformationalVersion); a dependency's names
    // another commit.
    const bytes = `stand-in for ${p.rid}\0 2.0.14+0427b9abbead3fa64c6655eb4290c537397131fa\0 ${version}+${builtFrom}\0`;
    fs.writeFileSync(path.join(artifact, p.binary), bytes, { mode: 0o644 });
    if (!licensed) continue;
    for (const file of licenseFiles(p.rid)) {
      const target = path.join(artifact, ...file.split("/"));
      fs.mkdirSync(path.dirname(target), { recursive: true });
      const source = file.startsWith("licenses/") ? path.join(committed, ...file.split("/").slice(1)) : null;
      if (source && fs.existsSync(source)) fs.copyFileSync(source, target);
      else fs.writeFileSync(target, `stand-in for ${file}\n`);
    }
  }
  return folder;
}

let packed;

// npm on Windows can't mark a file executable, so there the script packs only the Windows binary (as it refuses the rest).
const packable = process.platform === "win32" ? platforms.filter((p) => p.os === "win32") : platforms;

before(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-pack-"));
  const only = process.platform === "win32" ? packable.map((p) => `${p.os}-${p.cpu}`) : undefined;
  packed = pack({ binaries: binaries("all"), out: path.join(root, "out"), commit, only });
});

after(() => fs.rmSync(root, { recursive: true, force: true }));

test("the main package lists every platform package as an optional dependency at its own version", () => {
  const manifest = mainManifest(version);
  assert.equal(manifest.name, "haruspex");
  assert.equal(manifest.version, version);
  assert.deepEqual(manifest.bin, { haruspex: "bin/haruspex.js" });
  assert.deepEqual(
    manifest.optionalDependencies,
    Object.fromEntries(platforms.map((p) => [p.packageName, version])),
  );
  assert.equal(manifest.license, "Apache-2.0");
});

test("the main package asks for the least zod and valibot the modules are sound on, and only where the project has them", () => {
  const manifest = mainManifest(version);
  assert.deepEqual(manifest.peerDependencies, { zod: `>=${leastZod} <5`, valibot: `>=${leastValibot} <2` });
  assert.deepEqual(manifest.peerDependenciesMeta, { zod: { optional: true }, valibot: { optional: true } });
});

test("a platform package is installed only where its binary runs", () => {
  const linux = platformManifest(platforms.find((p) => p.rid === "linux-x64"), version);
  assert.deepEqual([linux.name, linux.os, linux.cpu, linux.libc], ["@haruspex.tools/linux-x64", ["linux"], ["x64"], ["glibc"]]);
  const windows = platformManifest(platforms.find((p) => p.rid === "win-x64"), version);
  assert.deepEqual([windows.os, windows.cpu, windows.libc], [["win32"], ["x64"], undefined]);
  assert.equal(windows.version, version);
  assert.equal(windows.bin, undefined, "the launcher runs the binary; npm never links it");
});

test("packs one tarball per platform and the main package, named by the version", () => {
  const names = packed.map((p) => path.basename(p.tarball)).sort();
  assert.deepEqual(names, [
    `haruspex-${version}.tgz`,
    ...packable.map((p) => `haruspex.tools-${p.os}-${p.cpu}-${version}.tgz`),
  ].sort());
  for (const p of packed) assert.ok(fs.existsSync(p.tarball), p.tarball);
});

test("the main package holds the launcher, the config schema, the licence and a readme", () => {
  const main = packed.find((p) => p.name === "haruspex");
  assert.deepEqual(main.files.map((f) => f.path).sort(), [
    "LICENSE",
    "README.md",
    "bin/haruspex.js",
    "haruspex.schema.json",
    "lib/launcher.js",
    "package.json",
  ]);
});

const schemaFile = new URL("../../../schemas/haruspex.schema.json", import.meta.url);

/** The text of `file` in the tarball at `tarball`. */
function inTarball(tarball, file) {
  const listed = spawnSync("tar", ["-xOzf", path.basename(tarball), `package/${file}`], { cwd: path.dirname(tarball), encoding: "utf8" });
  assert.equal(listed.status, 0, listed.stderr);
  return listed.stdout;
}

test("a preview's config schema is the repository's, byte for byte, its $id main's address", () => {
  const schema = inTarball(packed.find((p) => p.name === "haruspex").tarball, "haruspex.schema.json");
  assert.equal(schema, fs.readFileSync(schemaFile, "utf8"));
  assert.equal(JSON.parse(schema).$id, "https://haruspex.tools/schemas/main/haruspex.schema.json");
});

test("a main package isn't laid out with a schema that names another address", () => {
  // A repository whose schema already names a release: right for that release, wrong for a preview or another release.
  const schema = path.join(root, "named-0.1.0.schema.json");
  const main = "https://haruspex.tools/schemas/main/haruspex.schema.json";
  fs.writeFileSync(schema, fs.readFileSync(schemaFile, "utf8").replace(main, main.replace("main", "v0.1.0")));
  const stage = (name, version, at) => {
    const folder = path.join(root, name);
    fs.mkdirSync(folder);
    stageMain(folder, version, at, schema);
    return folder;
  };
  assert.deepEqual(fs.readFileSync(path.join(stage("stage-own", "0.1.0", "v0.1.0"), "haruspex.schema.json")), fs.readFileSync(schema));
  assert.throws(() => stage("stage-preview", version, "main"), /v0\.1\.0.*main/s);
  assert.throws(() => stage("stage-other", "0.2.0", "v0.2.0"), (e) => ["v0.1.0", "v0.2.0", "on main"].every((part) => e.message.includes(part)));
});

test("each platform package holds its binary, with the licences that came with it and a readme", () => {
  for (const platform of packable) {
    const p = packed.find((q) => q.name === platform.packageName);
    assert.deepEqual(
      p.files.map((f) => f.path).sort(),
      [...licenseFiles(platform.rid), "README.md", platform.binary, "package.json"].sort(),
    );
  }
});

test("refuses an artifact that lacks a licence, naming the artifact and the file", () => {
  // One platform's artifact without ScriptDom's notice, as if the publish had left it out.
  const folder = binaries("unlicensed");
  const notice = fs
    .readdirSync(committed)
    .filter((name) => name.startsWith("Microsoft.SqlServer.TransactSql.ScriptDom."))
    .map((name) => `licenses/${name}/NOTICE.txt`)[0];
  assert.ok(notice, "ScriptDom's licences are committed");
  fs.rmSync(path.join(folder, "haruspex-linux-arm64", ...notice.split("/")));
  assert.throws(
    () => pack({ binaries: folder, out: path.join(root, "out-unlicensed"), commit, host: "linux" }),
    (error) =>
      error.message.includes("haruspex-linux-arm64") &&
      error.message.includes(notice) &&
      !error.message.includes("haruspex-linux-x64"),
  );
  assert.equal(fs.existsSync(path.join(root, "out-unlicensed")), false, "nothing is written when a binary is refused");
});

test("refuses an artifact without the .NET runtime's licences or haruspex's own", () => {
  const folder = binaries("no-runtime");
  fs.rmSync(path.join(folder, "haruspex-osx-arm64", "licenses", "Microsoft.NETCore.App.Runtime.NativeAOT.osx-arm64.10.0.15"), {
    recursive: true,
  });
  fs.rmSync(path.join(folder, "haruspex-win-x64", "LICENSE"));
  assert.throws(
    () => pack({ binaries: folder, out: path.join(root, "out-no-runtime"), commit, host: "linux" }),
    (error) =>
      /haruspex-osx-arm64: licenses\/Microsoft\.NETCore\.App\.Runtime\.NativeAOT\.osx-arm64\.<version>/.test(error.message) &&
      /haruspex-win-x64: LICENSE/.test(error.message),
  );
});

test("refuses an artifact whose committed licence differs from the repository's", () => {
  const folder = binaries("altered");
  const file = stagedLicenses("linux-x64").find((f) => f.startsWith("licenses/System.CommandLine."));
  fs.writeFileSync(path.join(folder, "haruspex-linux-x64", ...file.split("/")), "Copyright nobody\n");
  assert.throws(
    () => pack({ binaries: folder, out: path.join(root, "out-altered"), commit, host: "linux" }),
    (error) => error.message.includes(file) && error.message.includes("differs"),
  );
});

test("refuses artifacts that hold the binaries alone, as CI's did before they carried their licences", () => {
  assert.throws(
    () => pack({ binaries: binaries("bare", commit, undefined, false), out: path.join(root, "out-bare"), commit, host: "linux" }),
    (error) => platforms.every((p) => error.message.includes(`haruspex-${p.rid}:`)),
  );
});

test("a binary for Linux or macOS is packed executable", (t) => {
  if (process.platform === "win32") return t.skip("npm on Windows packs no file executable, so the script packs none there");
  for (const platform of platforms.filter((p) => p.os !== "win32")) {
    // The mode npm reports is the one it wrote into the tarball, which npm keeps when it installs the package.
    const mode = packed.find((q) => q.name === platform.packageName).files.find((f) => f.path === platform.binary).mode;
    assert.equal(mode & 0o111, 0o111, `${platform.binary} in ${platform.packageName} is mode ${mode.toString(8)}`);
  }
});

test("on Windows, refuses to pack a binary for Linux or macOS", () => {
  // npm there writes every file as mode 644, and such a binary would install unable to run.
  assert.throws(
    () => pack({ binaries: binaries("all"), out: path.join(root, "out-windows"), commit, host: "win32" }),
    (error) => /executable/.test(error.message) && error.message.includes("--only win32-x64"),
  );
  assert.equal(fs.existsSync(path.join(root, "out-windows")), false);
});

test("refuses a binary built from another commit, naming it", () => {
  const other = "1111111111111111111111111111111111111111";
  assert.throws(
    () => pack({ binaries: binaries("other", other), out: path.join(root, "out-other"), commit, host: "linux" }),
    (error) => error.message.includes("haruspex-linux-x64") && error.message.includes(commit),
  );
  assert.equal(fs.existsSync(path.join(root, "out-other")), false, "nothing is written when a binary is refused");
});

test("refuses a missing platform unless it is left out by name", () => {
  const some = binaries("some", commit, ["osx-arm64", "win-x64"]);
  assert.throws(
    () => pack({ binaries: some, out: path.join(root, "out-some"), commit, host: "linux" }),
    (error) => error.message.includes("linux-x64") && error.message.includes("--only"),
  );
  const only = pack({ binaries: some, out: path.join(root, "out-only"), commit, only: ["win32-x64"] });
  assert.deepEqual(only.map((p) => p.name).sort(), ["@haruspex.tools/win32-x64", "haruspex"]);
});

test("refuses a platform name it doesn't know", () => {
  assert.throws(
    () => pack({ binaries: binaries("all"), out: path.join(root, "out-x"), commit, only: ["darwin-arm"] }),
    /darwin-arm\b.*darwin-arm64/s,
  );
});

test("the licence check the native job runs before its upload passes a full folder and fails one missing a file", () => {
  // As CI runs it on publish/ before the binary is uploaded, so an artifact without its licences is never handed out.
  const script = fileURLToPath(new URL("../licenses.mjs", import.meta.url));
  const folder = path.join(binaries("checked", commit, ["linux-x64"]), "haruspex-linux-x64");
  const full = spawnSync(process.execPath, [script, folder, "linux-x64"], { encoding: "utf8" });
  assert.equal(full.status, 0, full.stderr);

  fs.rmSync(path.join(folder, "LICENSE"));
  const partial = spawnSync(process.execPath, [script, folder, "linux-x64"], { encoding: "utf8" });
  assert.equal(partial.status, 1);
  assert.match(partial.stderr, /LICENSE, haruspex's own/);
});

// A release: the packages carry the tag's version, and every binary must say it (`0.1.0+<commit>`).

test("packs a release at its version, each package naming the others at it", () => {
  const out = path.join(root, "out-release");
  const release = pack({
    binaries: binaries("release", commit, undefined, true, "0.1.0"),
    out,
    commit,
    release: "0.1.0",
    only: process.platform === "win32" ? ["win32-x64"] : undefined,
  });
  assert.deepEqual(
    release.map((p) => path.basename(p.tarball)).sort(),
    ["haruspex-0.1.0.tgz", ...packable.map((p) => `haruspex.tools-${p.os}-${p.cpu}-0.1.0.tgz`)].sort(),
  );
  const manifest = JSON.parse(inTarball(path.join(out, "haruspex-0.1.0.tgz"), "package.json"));
  assert.equal(manifest.version, "0.1.0");
  assert.deepEqual(manifest.optionalDependencies, Object.fromEntries(platforms.map((p) => [p.packageName, "0.1.0"])));

  // Its config schema names the release's own address, as the site's copy at that address does, and is otherwise the repository's.
  const [main, own] = ["main", "v0.1.0"].map((at) => `"$id": "https://haruspex.tools/schemas/${at}/haruspex.schema.json"`);
  const source = fs.readFileSync(schemaFile, "utf8");
  assert.ok(source.includes(main));
  assert.equal(inTarball(path.join(out, "haruspex-0.1.0.tgz"), "haruspex.schema.json"), source.replace(main, own));
});

test("refuses a preview's binaries for a release, and a release's for a preview", () => {
  assert.throws(
    () => pack({ binaries: binaries("preview-for-release"), out: path.join(root, "out-pfr"), commit, release: "0.1.0", host: "linux" }),
    (error) => error.message.includes("haruspex-linux-x64") && error.message.includes("0.1.0"),
  );
  assert.equal(fs.existsSync(path.join(root, "out-pfr")), false);
  const releaseBinaries = binaries("release-for-preview", commit, undefined, true, "0.1.0");
  assert.throws(
    () => pack({ binaries: releaseBinaries, out: path.join(root, "out-rfp"), commit, host: "linux" }),
    (error) => error.message.includes("haruspex-linux-x64") && error.message.includes(version),
  );
  assert.equal(fs.existsSync(path.join(root, "out-rfp")), false);
});

test("refuses a release's version that isn't a plain major.minor.patch, before reading a binary", () => {
  for (const bad of ["0.1.0-rc.1", "v0.1.0", "0.0.0"]) {
    assert.throws(
      () => pack({ binaries: path.join(root, "nowhere"), out: path.join(root, "out-bad"), commit, release: bad, host: "linux" }),
      /0\.0\.0|major\.minor\.patch/,
      bad,
    );
  }
});

test("the script takes a release's version as --release", () => {
  const script = fileURLToPath(new URL("../pack.mjs", import.meta.url));
  const out = path.join(root, "out-cli");
  const result = spawnSync(
    process.execPath,
    [script, "--binaries", binaries("cli", commit, ["win-x64"], true, "0.1.0"), "--out", out, "--commit", commit,
      "--release", "0.1.0", "--only", "win32-x64"],
    { encoding: "utf8" },
  );
  assert.equal(result.status, 0, result.stderr);
  assert.deepEqual(fs.readdirSync(out).sort(), ["haruspex-0.1.0.tgz", "haruspex.tools-win32-x64-0.1.0.tgz"]);

  const refused = spawnSync(
    process.execPath,
    [script, "--binaries", binaries("cli-rc"), "--out", path.join(root, "out-cli-rc"), "--commit", commit, "--release", "0.1.0-rc.1"],
    { encoding: "utf8" },
  );
  assert.equal(refused.status, 1);
  assert.match(refused.stderr, /major\.minor\.patch/);
});
