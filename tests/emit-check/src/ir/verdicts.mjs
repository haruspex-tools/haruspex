// What the IR package's reader makes of each document in a folder, and of each edit of it: the path it refuses it at, or null
// when it reads it. A document is <name>.json, and its edits, when it has any, are <name>.edits.json, a list of [start, length,
// text] in bytes, each made alone to the document's own text. IrPackageReaderTests holds the answers to haruspex's own reader's.
import fs from "node:fs";
import path from "node:path";
import { IrFormatError, readIr } from "../../../../packaging/npm/ir/index.mjs";

/** The path a text is refused at, or null. */
function verdict(text) {
  try {
    readIr(text);
    return null;
  } catch (error) {
    // Anything but a refusal is a fault of the reader's, which the test should see as one.
    if (error instanceof IrFormatError) return error.path;
    throw error;
  }
}

const folder = process.argv[2];
const verdicts = {};
for (const file of fs.readdirSync(folder).filter((name) => !name.endsWith(".edits.json"))) {
  const bytes = fs.readFileSync(path.join(folder, file));
  const edits = path.join(folder, file.replace(/\.json$/, ".edits.json"));
  verdicts[file] = !fs.existsSync(edits)
    ? [verdict(bytes.toString("utf8"))]
    : JSON.parse(fs.readFileSync(edits, "utf8")).map(([start, length, text]) =>
        verdict(Buffer.concat([bytes.subarray(0, start), Buffer.from(text, "utf8"), bytes.subarray(start + length)]).toString("utf8")),
      );
}
process.stdout.write(JSON.stringify(verdicts));
