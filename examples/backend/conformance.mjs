// Holds the backend beside this, predicates.mjs, to what SQL Server returned for haruspex's own test databases.
// docs/writing-a-backend.md explains it.
//
//   node conformance.mjs
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { conformance } from "@haruspex.tools/ir/conformance";

const backend = fileURLToPath(new URL("predicates.mjs", import.meta.url));
const folder = fs.mkdtempSync(path.join(os.tmpdir(), "predicates-"));

const report = await conformance({
  view: "mssql",
  load: async (document, text) => {
    // The backend is a program, so it is run as one, on the file haruspex would have written.
    const [{ id, name, results }] = document.objects;
    const ir = path.join(folder, `${id}.json`);
    fs.writeFileSync(ir, text);
    const { status, stdout, stderr } = spawnSync(process.execPath, [backend, ir], { encoding: "utf8" });
    if (status !== 0) throw new Error(stderr);
    const module = path.join(folder, `${id}.mjs`);
    fs.writeFileSync(module, stdout);
    const predicates = await import(pathToFileURL(module).href);

    return {
      check: (_, value) => {
        const returned = results.length === 1 ? [value] : value;
        const wrong = returned.findIndex((result, i) => predicates[`is${name}Result${i + 1}`]?.(result) === false);
        return wrong < 0 ? { value } : { issues: [{ message: `is${name}Result${wrong + 1} says no`, path: results.length === 1 ? [] : [wrong] }] };
      },
    };
  },
  cannotRefuse: ({ encoding, inJsonText }) => {
    if (encoding === "rowset") return "It writes no function for a rowset.";
    if (inJsonText) return "It checks JSON text only as a string.";
    return undefined;
  },
});

fs.rmSync(folder, { recursive: true, force: true });
process.exitCode = report.passed ? 0 : 1;
