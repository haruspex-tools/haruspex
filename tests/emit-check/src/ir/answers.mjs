// What the IR package's helpers say of each IR document in a folder, and of each name in names.json, for
// IrPackageHelpersTests to hold to what haruspex's own code says of the same.
import fs from "node:fs";
import path from "node:path";
import * as ir from "../../../../packaging/npm/ir/index.mjs";

const folder = process.argv[2];

/** A type as text: what each node is, and how it holds each inside it. */
const shape = (type) =>
  `${"ref" in type ? `ref ${type.ref}` : type.kind}(${ir.children(type).map((child) => `${child.step}${child.index ?? ""}:${shape(child.type)}`).join(",")})`;

const answers = {};
for (const file of fs.readdirSync(folder).filter((name) => name !== "names.json")) {
  const document = ir.readIr(fs.readFileSync(path.join(folder, file), "utf8"));
  const graph = ir.typeGraph(document);
  const names = Object.keys(document.types).sort();
  answers[file] = {
    dependenciesFirst: graph.dependenciesFirst,
    types: Object.fromEntries(
      names.map((name) => [
        name,
        {
          references: graph.referencesOf(name),
          recursive: graph.isRecursive(name),
          encodings: [...graph.encodingsOf(name)].sort(),
          reached: [...graph.reachableFrom(ir.typeNamed(document, name).fields.map((field) => field.type))].sort(),
          onOneCycle: names.filter((other) => graph.onOneCycle(name, other)),
          row: ir.rowFields(ir.typeNamed(document, name)).map((field) => `${JSON.stringify(field.name)} ${field.presence} ${field.nullable} ${shape(field.type)}`),
        },
      ]),
    ),
    objects: document.objects.map((object) => ({
      parameters: object.parameters.map((parameter) => `${ir.parameterKey(parameter)} ${shape(parameter.type)}`),
      results: (object.results ?? []).map((result) => ({
        fewest: ir.fewestItems(result),
        most: ir.mostItems(result),
        references: ir.references(result.type),
        within: ir.within(result.type).length,
      })),
    })),
  };
}

const names = JSON.parse(fs.readFileSync(path.join(folder, "names.json"), "utf8")).map((name) => [
  ir.isIdentifier(name),
  ir.isReserved(name),
  ir.isUnusableKey(name),
  ir.isInheritedMember(name),
  ir.pathKey(name),
  ir.schemaName(name),
  ir.parametersName(name),
  ir.outputName(name),
]);
process.stdout.write(JSON.stringify({ documents: answers, names }));
