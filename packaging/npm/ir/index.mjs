// What a backend written in JavaScript or TypeScript reads haruspex's IR with. It uses nothing of Node's own, so it runs
// wherever modules do. What each is for: api.d.mts.
export { IrFormatError } from "./lib/error.mjs";
export { readIr, readableVersions, versionOf } from "./lib/read.mjs";
export { children, references, typeNamed, within } from "./lib/walk.mjs";
export { typeGraph } from "./lib/graph.mjs";
export { fewestItems, mostItems, rowFields } from "./lib/rows.mjs";
export { isIdentifier, isInheritedMember, isReserved, isUnusableKey, outputName, parameterKey, parametersName, pathKey, schemaName } from "./lib/names.mjs";
