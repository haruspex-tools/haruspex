// Turns the IR package (packaging/npm/ir) into a tarball with `npm pack`, without publishing anything. It holds no binary, so
// it is packed apart from the rest, from a clone alone; no workflow runs this yet (packaging/npm/README.md).
//
//   node packaging/npm/pack-ir.mjs [--out artifacts/npm] [--commit <sha>] [--release <version>]
//
// Its version is the one the haruspex package of the same commit or release has.
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { head, npmPack } from "./pack.mjs";
import { stageIr } from "./packages.mjs";
import { previewVersion, releaseVersion } from "./version.mjs";

/** Packs the IR package into `out`, and returns its tarball's path and the files npm put in it. */
export function packIr({ out, commit, release }) {
  const version = release === undefined ? previewVersion(commit) : releaseVersion(release);
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-ir-"));
  try {
    stageIr(folder, version);
    const { filename, files } = npmPack(folder);
    fs.mkdirSync(out, { recursive: true });
    const tarball = path.join(out, filename);
    fs.copyFileSync(path.join(folder, filename), tarball);
    return { tarball, files };
  } finally {
    fs.rmSync(folder, { recursive: true, force: true });
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const { values } = parseArgs({
      options: { out: { type: "string", default: path.join("artifacts", "npm") }, commit: { type: "string" }, release: { type: "string" } },
    });
    console.log(packIr({ ...values, commit: values.commit ?? head() }).tarball);
  } catch (error) {
    console.error(`pack-ir: ${error.message}`);
    process.exitCode = 1;
  }
}
