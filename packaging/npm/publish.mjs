// Publishes a release's npm tarballs, the ones pack.mjs made with --release, to the registry. The release workflow runs it
// (.github/workflows/release.yml); packaging/npm/README.md, "A release", says how the registry knows the workflow.
//
//   node packaging/npm/publish.mjs --tarballs <folder> [--dry-run]
//
// Every platform package goes first and `haruspex` last, since `haruspex` names each of them, at its own version, as an
// optional dependency: published first, it would install for a while without its binary. A version the registry already
// holds is skipped when it is the same tarball, so a rerun after a partial failure carries on where it stopped, and
// refused when it isn't. With --dry-run npm only reports what it would publish.
import { spawnSync } from "node:child_process";
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { platforms } from "./packages.mjs";
import { releaseVersion } from "./version.mjs";

/**
 * The packages in the order they are published: each platform's, then `haruspex`. Refuses a set that isn't exactly the
 * release's six packages at one release version, so that nothing is published from a partial or mixed folder.
 */
export function publishOrder(found) {
  const versions = [...new Set(found.map((f) => f.version))];
  if (versions.length !== 1) throw new Error(`a release's packages share one version, and these have ${versions.join(", ")}`);
  releaseVersion(versions[0]);

  const expected = [...platforms.map((p) => p.packageName), "haruspex"];
  const names = found.map((f) => f.name);
  const missing = expected.filter((name) => !names.includes(name));
  const unknown = names.filter((name) => !expected.includes(name));
  const repeated = names.filter((name, i) => names.indexOf(name) !== i);
  if (missing.length > 0 || unknown.length > 0 || repeated.length > 0) {
    throw new Error(
      "a release publishes haruspex and every platform's package, once each; " +
        [
          missing.length > 0 ? `missing ${missing.join(", ")}` : "",
          unknown.length > 0 ? `not a haruspex package: ${unknown.join(", ")}` : "",
          repeated.length > 0 ? `more than once: ${[...new Set(repeated)].join(", ")}` : "",
        ]
          .filter(Boolean)
          .join("; "),
    );
  }
  return expected.map((name) => found.find((f) => f.name === name));
}

/** A tarball's package name and version, from the `package.json` npm packed into it. */
function manifest(tarball) {
  const result = spawnSync("tar", ["-xOzf", tarball, "package/package.json"], { encoding: "utf8" });
  if (result.status !== 0) throw new Error(`can't read package/package.json in ${tarball}:\n${result.stderr}${result.error ?? ""}`);
  const { name, version } = JSON.parse(result.stdout);
  return { name, version, tarball };
}

/** The tarball's integrity as the registry records it (`dist.integrity`): its SHA-512, in base64. */
function integrity(tarball) {
  return `sha512-${crypto.createHash("sha512").update(fs.readFileSync(tarball)).digest("base64")}`;
}

/**
 * The integrity of `name@version` on the registry, or null when the registry hasn't that version. Any other failure stops
 * the run: guessing "not there" could publish over a registry that only failed to answer.
 */
function publishedIntegrity(npm, spec) {
  // --prefer-online: a rerun asks the registry itself, not a copy npm cached before the last run published.
  const result = npm(["view", spec, "dist.integrity", "--json", "--prefer-online"]);
  if (result.status === 0) {
    // npm prints nothing, not an error, for a package that exists without that version.
    return result.stdout.trim() === "" ? null : JSON.parse(result.stdout);
  }
  let code;
  try {
    code = JSON.parse(result.stdout).error?.code;
  } catch {
    code = undefined;
  }
  if (code === "E404") return null;
  throw new Error(`npm view ${spec} failed (${code ?? `exit ${result.status}`}):\n${result.stderr}`);
}

/**
 * Publishes the release's tarballs in `tarballs`, in `publishOrder`. `npm` runs npm with the given arguments and returns its
 * exit status and output; the tests give a stand-in. With `dryRun`, npm only reports what it would publish, and no
 * provenance is asked for, since it needs the OIDC token that only a real release's job is given.
 */
export function publish({ tarballs, npm = runNpm, dryRun = false, log = console.log }) {
  const files = fs
    .readdirSync(tarballs)
    .filter((file) => file.endsWith(".tgz"))
    // Absolute: npm reads a relative path without ./ (npm/haruspex-0.1.0.tgz) as a GitHub repository's owner/name.
    .map((file) => manifest(path.resolve(tarballs, file)));
  const order = publishOrder(files);

  // Every package is checked against the registry before the first is published, so a version that holds another tarball
  // stops the run with nothing published.
  const plan = order.map((p) => {
    const spec = `${p.name}@${p.version}`;
    const there = publishedIntegrity(npm, spec);
    if (there !== null && there !== integrity(p.tarball)) {
      throw new Error(
        `${spec} is already on the registry from another tarball (${there}), and a version can't be published twice. ` +
          "Release a new version.",
      );
    }
    return { ...p, spec, there: there !== null };
  });

  for (const p of plan) {
    if (p.there) {
      log(`${p.spec} is already published from this tarball; skipped`);
      continue;
    }
    const args = ["publish", p.tarball, "--access", "public", ...(dryRun ? ["--dry-run"] : ["--provenance"])];
    const result = npm(args);
    if (result.status !== 0) {
      throw new Error(`npm ${args.join(" ")} failed, and nothing after it was published:\n${result.stderr}${result.stdout}`);
    }
    log(`${p.spec} ${dryRun ? "would be published (dry run)" : "published"}`);
  }
}

/** Runs npm. The publish runs on Linux, where npm is a program, so no shell is needed. */
function runNpm(args) {
  const result = spawnSync("npm", args, { encoding: "utf8" });
  return { status: result.status ?? 1, stdout: result.stdout ?? "", stderr: `${result.stderr ?? ""}${result.error ?? ""}` };
}

function main() {
  const { values } = parseArgs({
    options: {
      tarballs: { type: "string" },
      "dry-run": { type: "boolean", default: false },
    },
  });
  if (!values.tarballs) throw new Error("give the folder of a release's tarballs with --tarballs <folder>");
  publish({ tarballs: values.tarballs, dryRun: values["dry-run"] });
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  } catch (error) {
    console.error(`publish: ${error.message}`);
    process.exitCode = 1;
  }
}
