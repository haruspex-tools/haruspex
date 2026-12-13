// Each character that the IR package's reader takes for an earlier one when it compares two names, with that one, for
// IrPackageHelpersTests to hold to the comparison haruspex's own reader makes.
import { folded } from "../../../../packaging/npm/ir/lib/names.mjs";

const first = new Map();
const same = [];
for (let c = 0; c < 0x110000; c++) {
  if (c >= 0xd800 && c < 0xe000) continue;
  const fold = folded(String.fromCodePoint(c));
  if (first.has(fold)) same.push([c, first.get(fold)]);
  else first.set(fold, c);
}
process.stdout.write(JSON.stringify(same));
