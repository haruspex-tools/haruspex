import { test } from "node:test";
import assert from "node:assert/strict";
import { schemaAddress, schemaFor } from "../schema-id.mjs";

const file = "haruspex.schema.json";
const main = `https://haruspex.tools/schemas/main/${file}`;
const release = `https://haruspex.tools/schemas/v1.2.3/${file}`;

/** A schema's text whose `$id` is `id`, with spacing, a letter of several bytes and no final newline, all of which must be kept. */
const schema = (id, rest = '"title":  "Größe"') => Buffer.from(`{\r\n  "$id" : ${JSON.stringify(id)},\n  ${rest}}`);
const from = `schemas/${file} at the tag v1.2.3`;

test("a schema's address is the folder it was taken from and its file", () => {
  assert.equal(schemaAddress("v1.2.3", file), release);
  assert.equal(schemaAddress("main", file), main);
});

test("a release's copy names the release's address, and no other byte changes", () => {
  assert.deepEqual(schemaFor(schema(main), file, "v1.2.3", from), schema(release));
});

test("a release's file that already names its own address is left as it is", () => {
  assert.deepEqual(schemaFor(schema(release), file, "v1.2.3", from), schema(release));
});

test("main's copy is left as it is", () => {
  assert.deepEqual(schemaFor(schema(main), file, "main", from), schema(main));
});

test("an IR schema is left as it is, at its own version's address", () => {
  const id = "https://haruspex.tools/schemas/ir/0.49.schema.json";
  assert.deepEqual(schemaFor(schema(id), "0.49.schema.json", "ir", from), schema(id));
  assert.throws(() => schemaFor(schema(id), "0.48.schema.json", "ir", from), /0\.49.*0\.48/s);
});

test("main's copy that names a release is refused", () => {
  assert.throws(() => schemaFor(schema(release), file, "main", from), (e) => e.message.includes(release) && e.message.includes(main));
});

test("any other $id is refused, naming the file, the $id found and those allowed", () => {
  for (const id of [
    `https://haruspex.tools/schemas/v1.2.4/${file}`,
    "https://haruspex.tools/schemas/main/haruspex.output.schema.json",
    `https://example.invalid/schemas/main/${file}`,
    `${main}#`,
    file,
    "",
  ]) {
    assert.throws(
      () => schemaFor(schema(id), file, "v1.2.3", from),
      (e) => [from, JSON.stringify(id), main, release].every((part) => e.message.includes(part)),
      id,
    );
  }
});

test("a file with no $id, or that isn't a JSON object, is refused", () => {
  for (const text of ["{}", '{"$id":7}', "null", "[]", "{", "", '{"properties":{"$id":"' + main + '"}}'])
    assert.throws(() => schemaFor(Buffer.from(text), file, "v1.2.3", from), (e) => e.message.includes(from), text);
  // A byte that isn't UTF-8, in text that would otherwise do.
  assert.throws(() => schemaFor(Buffer.concat([schema(main), Buffer.from([0xff])]), file, "v1.2.3", from), (e) => e.message.includes(from));
});

test("a file where the bytes to change are in doubt is refused", () => {
  // The address twice, and the $id written with an escape, so that its text isn't there at all.
  assert.throws(() => schemaFor(schema(main, `"$comment": "${main}"`), file, "v1.2.3", from), /once/);
  assert.throws(() => schemaFor(Buffer.from(`{"$id":"${main.replaceAll("/", "\\/")}"}`), file, "v1.2.3", from), /once/);
});

test("a release's copy that names main elsewhere is refused, since a reference there would lead to main's schema", () => {
  for (const ref of [
    '"$ref": "https://haruspex.tools/schemas/main/haruspex.output.schema.json"',
    '"$ref": "/schemas/main/haruspex.output.schema.json"',
    '"$ref": "https:\\/\\/haruspex.tools\\/schemas\\/main\\/haruspex.output.schema.json"',
  ])
    for (const id of [main, release]) assert.throws(() => schemaFor(schema(id, ref), file, "v1.2.3", from), /elsewhere/, ref);
});

test("a refusal says what to do next", () => {
  assert.throws(() => schemaFor(Buffer.from("{}"), file, "v1.2.3", from, "Do this."), /Do this\.$/);
});
