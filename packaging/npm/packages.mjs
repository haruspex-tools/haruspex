// What each npm package declares and holds. The platforms come from the launcher's table, the one list of them.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { createRequire } from "node:module";
import { schemaFor } from "../../site/schema-id.mjs";
import { copyLicenses } from "./licenses.mjs";

const require = createRequire(import.meta.url);
export const { platforms } = require("./haruspex/lib/launcher.js");

const here = path.dirname(fileURLToPath(import.meta.url));
const repository = path.resolve(here, "..", "..");

/** The least zod the generated module is sound on: ZodEmitter.LeastZod, to which NamedVersionsTests holds this. */
export const leastZod = "4.6.7";

/** The least valibot the generated Valibot module is sound on: ValibotEmitter.LeastValibot, to which NamedVersionsTests holds this. */
export const leastValibot = "1.6.0";

const common = {
  license: "Apache-2.0",
  repository: { type: "git", url: "git+https://github.com/haruspex-tools/haruspex.git" },
  homepage: "https://github.com/haruspex-tools/haruspex#readme",
};

/** The `haruspex` package: the launcher, which runs the binary from whichever platform package npm installed. */
export function mainManifest(version) {
  return {
    name: "haruspex",
    version,
    description:
      "Carries a SQL Server database's types into TypeScript by static analysis: Zod schemas, JSON Schema and a function " +
      "for each stored procedure, inferred from the database project's source.",
    keywords: ["sql-server", "t-sql", "zod", "typescript", "codegen", "static-analysis"],
    ...common,
    type: "commonjs",
    bin: { haruspex: "bin/haruspex.js" },
    // The launcher uses nothing newer than Node 16 (`node:` modules, `?.`, `??`), and npm only warns on this; 18 is the
    // floor esbuild states too. The tests and CI run it on Node 24 and later.
    engines: { node: ">=18" },
    // Exact versions: the launcher refuses a binary of any other version.
    optionalDependencies: Object.fromEntries(platforms.map((p) => [p.packageName, version])),
    // The generated module imports zod, and is sound only from the release its checks were observed on (ZodEmitter.LeastZod):
    // 4.4.3 counts a string's length in UTF-16 code units. Optional, since a project may emit only JSON Schema; npm then
    // installs nothing for it, but warns when the project's own zod is outside the range.
    // The Valibot module imports valibot, from the release its checks were observed on (ValibotEmitter.LeastValibot), and is
    // optional on the same terms: a project names one of the two, or neither.
    peerDependencies: { zod: `>=${leastZod} <5`, valibot: `>=${leastValibot} <2` },
    peerDependenciesMeta: { zod: { optional: true }, valibot: { optional: true } },
  };
}

/** A platform's package: its binary and its licences, installed only where `os`, `cpu` and (on Linux) `libc` match. */
export function platformManifest(platform, version) {
  return {
    name: platform.packageName,
    version,
    description: `The haruspex binary for ${platform.label}. Installed by the haruspex package; not for use on its own.`,
    ...common,
    os: [platform.os],
    cpu: [platform.cpu],
    ...(platform.libc ? { libc: [platform.libc] } : {}),
    // Yarn's Plug'n'Play keeps packages zipped; a binary has to be a file on disk to run, as esbuild's packages say too.
    preferUnplugged: true,
  };
}

/**
 * The name of the package a backend reads the IR with (ir/), in one place: the documentation and the example are held to it
 * (pack-ir.test.mjs). No release publishes it yet, so it isn't among the packages publish.mjs expects.
 */
export const irPackage = "@haruspex.tools/ir";

/** The IR package: JavaScript modules and their types, with nothing to install beside them and no script run on install. */
export function irManifest(version) {
  return {
    name: irPackage,
    version,
    description: "Reads haruspex's IR, what a SQL Server database's procedures return, for a backend that writes code from it.",
    keywords: ["sql-server", "t-sql", "codegen", "static-analysis", "haruspex"],
    ...common,
    type: "module",
    exports: {
      ".": { types: "./api.d.mts", default: "./index.mjs" },
      "./conformance": { types: "./conformance.d.mts", default: "./conformance.mjs" },
    },
    engines: { node: ">=18" },
    sideEffects: false,
  };
}

function writeJson(file, value) {
  fs.writeFileSync(file, `${JSON.stringify(value, null, 2)}\n`);
}

/**
 * Lays out the main package in an empty folder, ready for `npm pack`. `at` is where the site serves the config schema this package
 * holds, which becomes its `$id`: `main` for a preview, and a release's tag (`v0.1.0`), as its binary names it (SchemaAddress in
 * src/Haruspex.Cli). `schema` is the repository's file unless a test gives another.
 */
export function stageMain(folder, version, at, schema = path.join(repository, "schemas", "haruspex.schema.json")) {
  const source = path.join(here, "haruspex");
  fs.cpSync(path.join(source, "bin"), path.join(folder, "bin"), { recursive: true });
  fs.cpSync(path.join(source, "lib"), path.join(folder, "lib"), { recursive: true });
  fs.copyFileSync(path.join(source, "README.md"), path.join(folder, "README.md"));
  fs.copyFileSync(path.join(repository, "LICENSE"), path.join(folder, "LICENSE"));
  // So that a haruspex.json can name its schema in node_modules and an editor finds it with no network.
  const file = "haruspex.schema.json";
  const next = "Correct the file on main; a release's tag can't be edited, so one already pushed needs a new version.";
  fs.writeFileSync(path.join(folder, file), schemaFor(fs.readFileSync(schema), file, at, `schemas/${file}, packed as ${version}`, next));
  writeJson(path.join(folder, "package.json"), mainManifest(version));
}

/**
 * Lays out a platform's package in an empty folder: its binary, made executable, and the licences that came with it in
 * its artifact (haruspex's `LICENSE` and the `licenses` folder), which pack.mjs has checked are all there.
 */
export function stagePlatform(folder, platform, version, binary) {
  const target = path.join(folder, platform.binary);
  fs.copyFileSync(binary, target);
  // A CI artifact loses the executable bit, and npm packs the mode a file has (except on Windows, where pack.mjs refuses).
  fs.chmodSync(target, 0o755);
  copyLicenses(path.dirname(binary), folder);
  fs.writeFileSync(
    path.join(folder, "README.md"),
    `# ${platform.packageName}\n\nThe [haruspex](https://github.com/haruspex-tools/haruspex) binary for ${platform.label}. ` +
      "Install `haruspex`, which installs this package where it runs; it is not for use on its own.\n\n" +
      "The binary contains the .NET runtime and the libraries haruspex uses; their licences and notices are in `licenses`, " +
      "and haruspex's own is `LICENSE`.\n",
  );
  writeJson(path.join(folder, "package.json"), platformManifest(platform, version));
}

const fixtures = path.join(repository, "tests", "fixtures");
const recordedRows = ".rows.verified.json";

/** Each fixture with recorded rows, by its folder's name, and the files that hold them. */
function recordedFixtures() {
  return fs
    .readdirSync(fixtures)
    .sort()
    .map((name) => ({ name, expected: path.join(fixtures, name, "expected") }))
    .filter(({ expected }) => fs.existsSync(expected))
    .map(({ name, expected }) => ({
      name,
      files: fs.readdirSync(expected).sort().filter((file) => file.endsWith(recordedRows)).map((file) => path.join(expected, file)),
    }))
    .filter(({ files }) => files.length > 0);
}

/**
 * The conformance kit's cases, as a module: each fixture procedure with recorded rows (tests/fixtures/README.md), its IR's text and
 * the rows', with the space between their tokens left out. They are written here, from the files the tests hold to haruspex and to
 * SQL Server, and not committed again, so the package can't hold others.
 */
export function conformanceCases() {
  const dense = (file) => fs.readFileSync(file, "utf8").replace(/("(?:[^"\\]|\\.)*")|\s+/g, (_, string = "") => string);
  const cases = recordedFixtures()
    .flatMap(({ files }) => files)
    .map((rows) => ({ ir: dense(`${rows.slice(0, -recordedRows.length)}.ir.verified.json`), rows: dense(rows) }));
  if (cases.length === 0) throw new Error(`no recorded rows were found under ${fixtures}`);
  return `export const cases = [\n${cases.map((held) => `  ${JSON.stringify(held)},\n`).join("")}];\n`;
}

/**
 * Lays out the IR package in an empty folder, ready for `npm pack`: everything in `ir`, the kit's cases, haruspex's licence and, in
 * `licenses`, that of each fixture the cases come from that has one, since its notice has to go with every copy.
 */
export function stageIr(folder, version) {
  fs.cpSync(path.join(here, "ir"), folder, { recursive: true });
  fs.writeFileSync(path.join(folder, "lib", "cases.mjs"), conformanceCases());
  fs.copyFileSync(path.join(repository, "LICENSE"), path.join(folder, "LICENSE"));
  fs.mkdirSync(path.join(folder, "licenses"));
  for (const { name } of recordedFixtures()) {
    const license = path.join(fixtures, name, "license.txt");
    if (fs.existsSync(license)) fs.copyFileSync(license, path.join(folder, "licenses", `${name}.txt`));
  }
  writeJson(path.join(folder, "package.json"), irManifest(version));
}
