// The one place that sets a schema's `$id`: a copy's `$id` is the address that serves what the copy says, so a release's copies
// name `/schemas/v1.2.3/` and every other build's name `/schemas/main/`, as SchemaAddress (src/Haruspex.Cli) names them in the
// files the command writes. The repository's own files name `main`. Why:
// docs/decisions/0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md.

/** The folder of every schema on the site: HaruspexSite.Schemas (src/Haruspex.Ir), to which SiteTests holds it. */
const schemas = "https://haruspex.tools/schemas/";

/** The address of the schema `file` as `at` holds it: `main`, a release's tag (`v1.2.3`), or `ir` for an IR schema. */
export function schemaAddress(at, file) {
  return `${schemas}${at}/${file}`;
}

/**
 * The bytes of the schema `file` as `at` serves them: `bytes` with its `$id` the address at `at`, and no other byte changed.
 *
 * A release's file may name `main`'s address, as the repository's files do, or already the release's own; a file of `main` or of
 * the IR must name its own address already. Anything else is refused, never guessed at or passed on: the error names the file
 * as `from` says it, the `$id` found and those allowed, and ends with `next`, what the maintainer does about it. A release's copy that names
 * `main`'s schemas anywhere else is refused too, since a reference there would lead out of the release.
 */
export function schemaFor(bytes, file, at, from, next = "Correct the file.") {
  const refuse = (why) => {
    throw new Error(`${from}: ${why}. ${next}`);
  };
  const released = at !== "main" && at !== "ir";
  const wanted = schemaAddress(at, file);
  const allowed = released ? [schemaAddress("main", file), wanted] : [wanted];

  const schema = parse(bytes);
  if (schema === undefined) refuse("it isn't JSON in UTF-8");
  const id = schema?.$id;
  if (!allowed.includes(id)) refuse(`its $id is ${JSON.stringify(id) ?? "missing"}, where ${allowed.join(" or ")} was expected`);

  // The address as the file writes it. Were it there twice, or only with escapes, the bytes to change would be a guess.
  const found = Buffer.from(JSON.stringify(id));
  const start = bytes.indexOf(found);
  if (start < 0 || bytes.indexOf(found, start + 1) >= 0) refuse(`its $id, ${id}, isn't written there exactly once`);
  const copy = Buffer.concat([bytes.subarray(0, start), Buffer.from(JSON.stringify(wanted)), bytes.subarray(start + found.length)]);

  // Written again from what was parsed, so that an escaped slash hides nothing.
  if (released && JSON.stringify(parse(copy)).includes("/schemas/main/")) refuse("it names an address under /schemas/main/ elsewhere than in its $id");
  return copy;
}

function parse(bytes) {
  try {
    return JSON.parse(new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes));
  } catch {
    return undefined;
  }
}
