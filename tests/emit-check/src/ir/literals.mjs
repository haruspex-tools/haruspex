// Writes each IR document in a folder, as the IR package's reader gives it, as a TypeScript module that says it is an
// IrDocument, so that tsc holds the package's types to every document (IrPackageTypesTests).
import fs from "node:fs";
import path from "node:path";
import { readIr } from "../../../../packaging/npm/ir/index.mjs";

const folder = process.argv[2];
for (const file of fs.readdirSync(folder).filter((name) => name.endsWith(".json") && name !== "tsconfig.json")) {
  const document = readIr(fs.readFileSync(path.join(folder, file), "utf8"));
  fs.writeFileSync(
    path.join(folder, file.replace(/\.json$/, ".mts")),
    `import type { IrDocument } from "haruspex-ir";\nexport const document: IrDocument = ${JSON.stringify(document, null, 1)};\n`,
  );
}
