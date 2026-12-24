// The bill of materials over stand-in binaries, a stand-in lock file and stand-in packages folder: what it lists, how the
// parts relate, and that it is the same bytes each time.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { sbom } from "../sbom.mjs";
import { committed } from "../../npm/licenses.mjs";
import { fileURLToPath } from "node:url";

const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";
const created = "2026-12-06T10:00:00Z";
let root;
let binaries;
let lock;
let packages;

const rids = ["linux-x64", "win-x64"];

before(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-sbom-"));
  binaries = path.join(root, "binaries");
  for (const rid of rids) {
    const folder = path.join(binaries, `haruspex-${rid}`);
    fs.mkdirSync(path.join(folder, "licenses", `Microsoft.NETCore.App.Runtime.NativeAOT.${rid}.10.0.15`), { recursive: true });
    fs.mkdirSync(path.join(folder, "licenses", `runtime.${rid}.Microsoft.DotNet.ILCompiler.10.0.15`), { recursive: true });
    for (const library of ["System.CommandLine.2.0.14", "NodaTime.3.3.1", "YamlDotNet.18.1.2"]) {
      fs.mkdirSync(path.join(folder, "licenses", library), { recursive: true });
    }
    fs.writeFileSync(path.join(folder, rid.startsWith("win") ? "haruspex.exe" : "haruspex"), `binary for ${rid}`);
  }
  lock = path.join(root, "packages.lock.json");
  fs.writeFileSync(
    lock,
    JSON.stringify({
      version: 1,
      dependencies: {
        "net10.0": {
          "System.CommandLine": { type: "Direct", requested: "[2.0.14, )", resolved: "2.0.14", contentHash: Buffer.alloc(64, 1).toString("base64") },
          NodaTime: { type: "Transitive", resolved: "3.3.1", contentHash: Buffer.alloc(64, 2).toString("base64") },
          "haruspex.ir": { type: "Project" },
          YamlDotNet: { type: "CentralTransitive", requested: "[18.1.2, )", resolved: "18.1.2", contentHash: Buffer.alloc(64, 3).toString("base64") },
        },
      },
    }),
  );
  packages = path.join(root, "nuget");
  for (const [id, version, license] of [["System.CommandLine", "2.0.14", "MIT"], ["NodaTime", "3.3.1", "Apache-2.0"]]) {
    const folder = path.join(packages, id.toLowerCase(), version);
    fs.mkdirSync(folder, { recursive: true });
    fs.writeFileSync(
      path.join(folder, `${id.toLowerCase()}.nuspec`),
      `<?xml version="1.0"?>\n<package><metadata><id>${id}</id><license type="expression">${license}</license></metadata></package>\n`,
    );
  }
  // YamlDotNet's nuspec is left out: its licence is then not asserted.
  // A signed package's own hash isn't the lock file's content hash, which NuGet takes without the signature.
  for (const [id, version] of [["System.CommandLine", "2.0.14"], ["NodaTime", "3.3.1"], ["YamlDotNet", "18.1.2"]]) {
    const folder = path.join(packages, id.toLowerCase(), version);
    fs.mkdirSync(folder, { recursive: true });
    fs.writeFileSync(path.join(folder, `${id.toLowerCase()}.${version}.nupkg`), `the signed package ${id} ${version}`);
  }
});

after(() => fs.rmSync(root, { recursive: true, force: true }));

const make = () => sbom({ binaries, version: "0.1.0", commit, created, lock, packages });

test("is an SPDX 2.3 document for the release, dated at the commit", () => {
  const doc = make();
  assert.equal(doc.spdxVersion, "SPDX-2.3");
  assert.equal(doc.dataLicense, "CC0-1.0");
  assert.equal(doc.SPDXID, "SPDXRef-DOCUMENT");
  assert.equal(doc.name, "haruspex-0.1.0");
  assert.equal(doc.documentNamespace, "https://github.com/haruspex-tools/haruspex/releases/download/v0.1.0/haruspex-0.1.0.spdx.json");
  assert.equal(doc.creationInfo.created, created);
});

test("describes each platform's binary, by its SHA-256, at the release's version", () => {
  const doc = make();
  const described = doc.relationships.filter((r) => r.relationshipType === "DESCRIBES").map((r) => r.relatedSpdxElement);
  assert.deepEqual(described, ["SPDXRef-haruspex-linux-x64", "SPDXRef-haruspex-win-x64"]);
  const linux = doc.packages.find((p) => p.SPDXID === "SPDXRef-haruspex-linux-x64");
  assert.equal(linux.name, "haruspex");
  assert.equal(linux.versionInfo, "0.1.0");
  assert.equal(linux.licenseDeclared, "Apache-2.0");
  assert.deepEqual(linux.checksums, [
    { algorithm: "SHA256", checksumValue: crypto.createHash("sha256").update("binary for linux-x64").digest("hex") },
  ]);
  assert.equal(linux.downloadLocation, "https://github.com/haruspex-tools/haruspex/releases/download/v0.1.0/haruspex-0.1.0-linux-x64.tar.gz");
  const windows = doc.packages.find((p) => p.SPDXID === "SPDXRef-haruspex-win-x64");
  assert.match(windows.downloadLocation, /haruspex-0\.1\.0-win-x64\.zip$/);
  assert.ok(windows.externalRefs.some((r) => r.referenceLocator === `pkg:github/haruspex-tools/haruspex@${commit}`));
});

test("each binary contains every library the lock file resolves, and no project", () => {
  const doc = make();
  const ids = doc.packages.filter((p) => p.externalRefs?.some((r) => r.referenceLocator.startsWith("pkg:nuget/"))).map((p) => p.name);
  assert.ok(ids.includes("System.CommandLine") && ids.includes("NodaTime") && ids.includes("YamlDotNet"));
  assert.ok(!ids.includes("haruspex.ir"), "a project is part of haruspex, not a package of its own");
  for (const rid of rids) {
    const contains = doc.relationships
      .filter((r) => r.spdxElementId === `SPDXRef-haruspex-${rid}` && r.relationshipType === "CONTAINS")
      .map((r) => r.relatedSpdxElement);
    for (const library of ["SPDXRef-nuget-System.CommandLine-2.0.14", "SPDXRef-nuget-NodaTime-3.3.1", "SPDXRef-nuget-YamlDotNet-18.1.2"]) {
      assert.ok(contains.includes(library), `${rid} contains ${library}`);
    }
  }
});

test("a library carries its licence from its package, and its purl", () => {
  const doc = make();
  const commandLine = doc.packages.find((p) => p.SPDXID === "SPDXRef-nuget-System.CommandLine-2.0.14");
  assert.equal(commandLine.versionInfo, "2.0.14");
  assert.equal(commandLine.licenseDeclared, "MIT");
  assert.equal(commandLine.licenseConcluded, "NOASSERTION");
  assert.ok(commandLine.externalRefs.some((r) => r.referenceLocator === "pkg:nuget/System.CommandLine@2.0.14"));
  // A licence its package doesn't state is not asserted, never guessed.
  assert.equal(doc.packages.find((p) => p.name === "YamlDotNet").licenseDeclared, "NOASSERTION");
});

test("each binary contains its own platform's runtime, and was built by its own platform's compiler", () => {
  const doc = make();
  for (const rid of rids) {
    const runtime = `SPDXRef-nuget-Microsoft.NETCore.App.Runtime.NativeAOT.${rid}-10.0.15`;
    const compiler = `SPDXRef-nuget-runtime.${rid}.Microsoft.DotNet.ILCompiler-10.0.15`;
    assert.ok(doc.packages.some((p) => p.SPDXID === runtime), runtime);
    assert.ok(
      doc.relationships.some(
        (r) => r.spdxElementId === `SPDXRef-haruspex-${rid}` && r.relationshipType === "CONTAINS" && r.relatedSpdxElement === runtime,
      ),
    );
    assert.ok(
      doc.relationships.some(
        (r) => r.spdxElementId === compiler && r.relationshipType === "BUILD_TOOL_OF" && r.relatedSpdxElement === `SPDXRef-haruspex-${rid}`,
      ),
    );
  }
  const other = doc.relationships.filter(
    (r) => r.spdxElementId === "SPDXRef-haruspex-linux-x64" && r.relatedSpdxElement.includes("win-x64"),
  );
  assert.deepEqual(other, [], "the Linux binary holds no part of the Windows runtime");
});

test("every element a relationship names is in the document, and every SPDX ID is unique", () => {
  const doc = make();
  const ids = doc.packages.map((p) => p.SPDXID);
  assert.equal(new Set(ids).size, ids.length);
  for (const r of doc.relationships) {
    for (const id of [r.spdxElementId, r.relatedSpdxElement]) {
      assert.ok(id === "SPDXRef-DOCUMENT" || ids.includes(id), id);
    }
  }
  for (const id of ids) assert.match(id, /^SPDXRef-[A-Za-z0-9.-]+$/);
});

test("is the same document each time", () => {
  assert.equal(JSON.stringify(make()), JSON.stringify(make()));
});

test("refuses a binary folder without its runtime's licence folder, which names the runtime", () => {
  const folder = path.join(root, "bare", "haruspex-linux-x64");
  fs.mkdirSync(folder, { recursive: true });
  fs.writeFileSync(path.join(folder, "haruspex"), "binary");
  assert.throws(
    () => sbom({ binaries: path.join(root, "bare"), version: "0.1.0", commit, created, lock, packages }),
    /Microsoft\.NETCore\.App\.Runtime\.NativeAOT\.linux-x64/,
  );
});

test("refuses a library the lock file names that a binary carries no licence folder for", () => {
  // As if a package were added to the command and its licence not committed: the bill would list what the publish didn't
  // ship with its notices, so it is refused, as LicenseTests and the pack script refuse it.
  const folder = path.join(root, "unlicensed");
  fs.cpSync(binaries, folder, { recursive: true });
  fs.rmSync(path.join(folder, "haruspex-win-x64", "licenses", "YamlDotNet.18.1.2"), { recursive: true });
  assert.throws(
    () => sbom({ binaries: folder, version: "0.1.0", commit, created, lock, packages }),
    (error) => error.message.includes("haruspex-win-x64") && error.message.includes("YamlDotNet.18.1.2"),
  );
});

test("refuses a licence folder for a library the lock file doesn't name", () => {
  const folder = path.join(root, "extra");
  fs.cpSync(binaries, folder, { recursive: true });
  fs.mkdirSync(path.join(folder, "haruspex-linux-x64", "licenses", "LeftPad.1.0.0"));
  assert.throws(
    () => sbom({ binaries: folder, version: "0.1.0", commit, created, lock, packages }),
    (error) => error.message.includes("haruspex-linux-x64") && error.message.includes("LeftPad.1.0.0"),
  );
});

test("the command's own lock file and the committed licences make a bill that lists every library once", () => {
  // The repository as it is: a binary laid out as the publish lays it out, with the committed licence folders.
  const repository = fileURLToPath(new URL("../../../", import.meta.url));
  const folder = path.join(root, "real", "haruspex-linux-x64");
  fs.mkdirSync(path.join(folder, "licenses", "Microsoft.NETCore.App.Runtime.NativeAOT.linux-x64.10.0.15"), { recursive: true });
  fs.mkdirSync(path.join(folder, "licenses", "runtime.linux-x64.Microsoft.DotNet.ILCompiler.10.0.15"), { recursive: true });
  for (const entry of fs.readdirSync(committed, { withFileTypes: true }).filter((e) => e.isDirectory())) {
    fs.mkdirSync(path.join(folder, "licenses", entry.name));
  }
  fs.writeFileSync(path.join(folder, "haruspex"), "binary");
  // Its packages stand in for the restored ones, which a machine that runs only these tests may not have.
  const lockFile = path.join(repository, "src", "Haruspex.Cli", "packages.lock.json");
  const restored = path.join(root, "real-packages");
  for (const [id, { type, resolved }] of Object.values(JSON.parse(fs.readFileSync(lockFile, "utf8")).dependencies).flatMap(Object.entries)) {
    if (type === "Project") continue;
    const [name, at] = [id.toLowerCase(), resolved.toLowerCase()];
    fs.mkdirSync(path.join(restored, name, at), { recursive: true });
    fs.writeFileSync(path.join(restored, name, at, `${name}.${at}.nupkg`), id);
  }
  const doc = sbom({
    binaries: path.dirname(folder),
    version: "0.1.0",
    commit,
    created,
    lock: lockFile,
    packages: restored,
  });
  const libraries = doc.packages.filter((p) => p.SPDXID.startsWith("SPDXRef-nuget-") && !/NativeAOT|ILCompiler/.test(p.name));
  assert.deepEqual(
    libraries.map((p) => `${p.name}.${p.versionInfo}`).sort(),
    fs.readdirSync(committed, { withFileTypes: true }).filter((e) => e.isDirectory()).map((e) => e.name).sort(),
  );
});

test("each library's checksum is the SHA-512 of the package nuget.org serves, not the lock file's content hash", () => {
  const doc = make();
  for (const [id, version] of [["System.CommandLine", "2.0.14"], ["NodaTime", "3.3.1"], ["YamlDotNet", "18.1.2"]]) {
    const bytes = `the signed package ${id} ${version}`;
    assert.deepEqual(
      doc.packages.find((p) => p.name === id).checksums,
      [{ algorithm: "SHA512", checksumValue: crypto.createHash("sha512").update(bytes).digest("hex") }],
      id,
    );
  }
});

test("the runtime and the compiler carry no checksum, since their packages aren't restored where the bill is written", () => {
  const toolchain = make().packages.filter((p) => /NativeAOT|ILCompiler/.test(p.name));
  assert.equal(toolchain.length, 4);
  for (const part of toolchain) assert.equal(part.checksums, undefined, part.name);
});

test("refuses a library whose package isn't in the packages folder, naming the file", () => {
  const empty = path.join(root, "nuget-empty");
  fs.mkdirSync(empty, { recursive: true });
  assert.throws(
    () => sbom({ binaries, version: "0.1.0", commit, created, lock, packages: empty }),
    /system\.commandline\.2\.0\.14\.nupkg.*dotnet restore/s,
  );
});
