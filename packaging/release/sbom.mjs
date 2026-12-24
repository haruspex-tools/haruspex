// The release's software bill of materials: what each platform's binary is made of, as an SPDX 2.3 document (spdx.dev), which
// the GitHub Release holds and the release workflow attests (.github/workflows/release.yml).
//
//   node packaging/release/sbom.mjs --binaries <folder> --version <version> --commit <sha> --out <file>
//                                   [--lock src/Haruspex.Cli/packages.lock.json] [--packages <NuGet's packages folder>]
//
// It is written from what the build already records and checks, rather than by a scanner that guesses from the binary:
// - the libraries compiled in are those the command's lock file resolves (its Direct, Transitive and CentralTransitive
//   packages; its Project entries are haruspex's own projects, part of the binary itself), each with the licence its package
//   states and the SHA-512 of its .nupkg as nuget.org serves it, which a restore keeps, so that a reader can compare a download with
//   it. The lock file's content hash isn't that hash: NuGet takes it over the package without its signature;
// - the .NET runtime each binary links, and the AOT compiler that built it, are named by the folders the publish puts their
//   licences in beside the binary (packaging/licenses/README.md), so the versions are the ones that were linked.
// The two are checked against each other: a library the lock file names must have its licence folder beside the binary, and
// every library folder must be one the lock file names, so the bill lists what the publish shipped with its notices.
// A licence a package doesn't state is NOASSERTION, never guessed. The document is dated at the commit, so the same release
// gives the same bytes.
import { spawnSync } from "node:child_process";
import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";

const here = path.dirname(fileURLToPath(import.meta.url));
const repository = "https://github.com/haruspex-tools/haruspex";

/** An SPDX ID is letters, digits, `.` and `-` after `SPDXRef-`. NuGet ids and versions are made of those already. */
const spdxId = (...parts) => `SPDXRef-${parts.join("-").replace(/[^A-Za-z0-9.-]/g, "-")}`;

/** The release's archive for a platform, as the release workflow names it. */
const archive = (version, rid) => `haruspex-${version}-${rid}.${rid.startsWith("win-") ? "zip" : "tar.gz"}`;

/** The licence a package's nuspec states as an expression, or NOASSERTION when it states none or isn't there. */
function declaredLicense(packages, id, version) {
  const nuspec = path.join(packages, id.toLowerCase(), version.toLowerCase(), `${id.toLowerCase()}.nuspec`);
  if (!fs.existsSync(nuspec)) return "NOASSERTION";
  const found = /<license\s+type="expression"\s*>([^<]+)<\/license>/.exec(fs.readFileSync(nuspec, "utf8"));
  return found ? found[1].trim() : "NOASSERTION";
}

/** The SHA-512 of a package's file, in hex, from where a restore puts it. Refuses a package that isn't there. */
function packageHash(packages, id, version) {
  const [name, folder] = [id.toLowerCase(), version.toLowerCase()];
  const file = path.join(packages, name, folder, `${name}.${folder}.nupkg`);
  if (!fs.existsSync(file)) throw new Error(`${file} isn't there, and its hash goes in the bill: run dotnet restore src/Haruspex.Cli first`);
  return crypto.createHash("sha512").update(fs.readFileSync(file)).digest("hex");
}

/** A NuGet package as an SPDX package, with the SHA-512 of its file, in hex, where it is known. */
function nugetPackage(id, version, { sha512, license = "NOASSERTION" } = {}) {
  return {
    SPDXID: spdxId("nuget", id, version),
    name: id,
    versionInfo: version,
    downloadLocation: `https://www.nuget.org/api/v2/package/${id}/${version}`,
    filesAnalyzed: false,
    ...(sha512 ? { checksums: [{ algorithm: "SHA512", checksumValue: sha512 }] } : {}),
    licenseConcluded: "NOASSERTION",
    licenseDeclared: license,
    copyrightText: "NOASSERTION",
    externalRefs: [{ referenceCategory: "PACKAGE-MANAGER", referenceType: "purl", referenceLocator: `pkg:nuget/${id}@${version}` }],
  };
}

/** The libraries the command's lock file resolves, without haruspex's own projects. */
function libraries(lock, packages) {
  const graph = JSON.parse(fs.readFileSync(lock, "utf8")).dependencies;
  const frameworks = Object.keys(graph);
  if (frameworks.length !== 1) throw new Error(`${lock} has ${frameworks.length} frameworks, and the command is built for one`);
  return Object.entries(graph[frameworks[0]])
    .filter(([, entry]) => entry.type !== "Project")
    .map(([id, entry]) => nugetPackage(id, entry.resolved, { sha512: packageHash(packages, id, entry.resolved), license: declaredLicense(packages, id, entry.resolved) }))
    .sort((a, b) => a.SPDXID.localeCompare(b.SPDXID, "en"));
}

/** The runtime pack and the compiler package a binary's publish laid out licences for, by their folders' names. */
function runtimeOf(folder, rid) {
  const names = fs.existsSync(path.join(folder, "licenses")) ? fs.readdirSync(path.join(folder, "licenses")) : [];
  const find = (id) => {
    const match = names.map((n) => new RegExp(`^${id.replaceAll(".", "\\.")}\\.(\\d+\\.\\d+\\.\\d+.*)$`).exec(n)).find(Boolean);
    if (!match) throw new Error(`${folder} has no licences/${id}.<version>, which names the version the binary was built with`);
    return nugetPackage(id, match[1]);
  };
  return {
    runtime: find(`Microsoft.NETCore.App.Runtime.NativeAOT.${rid}`),
    compiler: find(`runtime.${rid}.Microsoft.DotNet.ILCompiler`),
  };
}

/**
 * Refuses a binary whose licence folders and the lock file's libraries differ. The publish lays out a folder per library it
 * compiles in (`<id>.<version>`, packaging/licenses), so the two lists are the same when the bill says what the binary holds:
 * a library without a folder would be listed though shipped without its notices, and a folder without a library would mean
 * the lock file isn't the one the binary was built from. The runtime's and the compiler's folders are named apart.
 */
function checkLicensed(folder, libraries) {
  const licences = path.join(folder, "licenses");
  const folders = (fs.existsSync(licences) ? fs.readdirSync(licences) : []).filter(
    (name) => !name.startsWith("Microsoft.NETCore.App.Runtime.NativeAOT.") && !/^runtime\.[^.]+.*\.Microsoft\.DotNet\.ILCompiler\./.test(name),
  );
  const named = libraries.map((l) => `${l.name}.${l.versionInfo}`);
  const unlicensed = named.filter((name) => !folders.includes(name));
  const unknown = folders.filter((name) => !named.includes(name));
  if (unlicensed.length > 0 || unknown.length > 0) {
    throw new Error(
      `${folder}'s licence folders don't match the command's lock file: ` +
        [
          unlicensed.length > 0 ? `no licences/ folder for ${unlicensed.join(", ")}` : "",
          unknown.length > 0 ? `licences/ folders for what the lock file doesn't name: ${unknown.join(", ")}` : "",
        ]
          .filter(Boolean)
          .join("; "),
    );
  }
}

/** The SPDX document for a release, from the folder of binaries laid out as haruspex-<rid>/ (CI's native artifacts). */
export function sbom({ binaries, version, commit, created, lock, packages }) {
  const rids = fs
    .readdirSync(binaries)
    .filter((name) => name.startsWith("haruspex-"))
    .map((name) => name.slice("haruspex-".length))
    .sort();
  if (rids.length === 0) throw new Error(`${binaries} holds no haruspex-<rid> folder`);

  const shared = libraries(lock, packages);
  const packagesOut = [];
  const relationships = [];
  const toolchain = new Map();

  for (const rid of rids) {
    const folder = path.join(binaries, `haruspex-${rid}`);
    const file = ["haruspex", "haruspex.exe"].map((name) => path.join(folder, name)).find((f) => fs.existsSync(f));
    if (!file) throw new Error(`${folder} holds no haruspex binary`);
    const id = spdxId("haruspex", rid);
    packagesOut.push({
      SPDXID: id,
      name: "haruspex",
      versionInfo: version,
      packageFileName: path.basename(file),
      downloadLocation: `${repository}/releases/download/v${version}/${archive(version, rid)}`,
      filesAnalyzed: false,
      checksums: [{ algorithm: "SHA256", checksumValue: crypto.createHash("sha256").update(fs.readFileSync(file)).digest("hex") }],
      licenseConcluded: "Apache-2.0",
      licenseDeclared: "Apache-2.0",
      copyrightText: "Copyright 2026 Richard Baker",
      primaryPackagePurpose: "APPLICATION",
      comment: `The haruspex command for ${rid}, compiled ahead of time with the .NET runtime it links.`,
      externalRefs: [{ referenceCategory: "PACKAGE-MANAGER", referenceType: "purl", referenceLocator: `pkg:github/haruspex-tools/haruspex@${commit}` }],
    });
    relationships.push({ spdxElementId: "SPDXRef-DOCUMENT", relationshipType: "DESCRIBES", relatedSpdxElement: id });
    for (const library of shared) {
      relationships.push({ spdxElementId: id, relationshipType: "CONTAINS", relatedSpdxElement: library.SPDXID });
    }
    const { runtime, compiler } = runtimeOf(folder, rid);
    checkLicensed(folder, shared);
    toolchain.set(runtime.SPDXID, runtime);
    toolchain.set(compiler.SPDXID, compiler);
    relationships.push({ spdxElementId: id, relationshipType: "CONTAINS", relatedSpdxElement: runtime.SPDXID });
    relationships.push({ spdxElementId: compiler.SPDXID, relationshipType: "BUILD_TOOL_OF", relatedSpdxElement: id });
  }

  return {
    spdxVersion: "SPDX-2.3",
    dataLicense: "CC0-1.0",
    SPDXID: "SPDXRef-DOCUMENT",
    name: `haruspex-${version}`,
    documentNamespace: `${repository}/releases/download/v${version}/haruspex-${version}.spdx.json`,
    creationInfo: { created, creators: ["Tool: haruspex packaging/release/sbom.mjs"] },
    packages: [...packagesOut, ...shared, ...[...toolchain.values()].sort((a, b) => a.SPDXID.localeCompare(b.SPDXID, "en"))],
    relationships,
  };
}

/** The commit's own date, in the form SPDX asks for (UTC, to the second), so the document doesn't change between runs. */
function commitDate(commit) {
  const result = spawnSync("git", ["show", "-s", "--format=%ct", commit], { encoding: "utf8" });
  if (result.status !== 0) throw new Error(`git show ${commit} failed:\n${result.stderr}`);
  return new Date(Number(result.stdout.trim()) * 1000).toISOString().replace(/\.\d{3}Z$/, "Z");
}

function main() {
  const { values } = parseArgs({
    options: {
      binaries: { type: "string" },
      version: { type: "string" },
      commit: { type: "string" },
      out: { type: "string" },
      lock: { type: "string", default: path.resolve(here, "..", "..", "src", "Haruspex.Cli", "packages.lock.json") },
      packages: { type: "string", default: process.env.NUGET_PACKAGES ?? path.join(os.homedir(), ".nuget", "packages") },
    },
  });
  for (const name of ["binaries", "version", "commit", "out"]) {
    if (!values[name]) throw new Error(`give --${name}`);
  }
  if (!/^[0-9a-f]{40}$/.test(values.commit)) throw new Error(`expected a commit as 40 lowercase hex digits, not ${values.commit}`);
  const document = sbom({ ...values, created: commitDate(values.commit) });
  fs.writeFileSync(values.out, `${JSON.stringify(document, null, 2)}\n`);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  } catch (error) {
    console.error(`sbom: ${error.message}`);
    process.exitCode = 1;
  }
}
