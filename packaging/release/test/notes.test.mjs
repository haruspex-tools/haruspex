// The release notes as the GitHub Release shows them: the file's relative links made absolute, at the release's tag.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { releaseBody } from "../notes.mjs";

const at = "https://github.com/haruspex-tools/haruspex/blob/v0.1.0/";

test("a relative link is made absolute, at the tag, from the notes' own folder", () => {
  const body = releaseBody("See [versioning](../versioning.md#how-you-find-out) and [npm](../../packaging/npm/README.md).\n",
    "docs/releases/0.1.0.md", "0.1.0");
  assert.equal(body, `See [versioning](${at}docs/versioning.md#how-you-find-out) and [npm](${at}packaging/npm/README.md).\n`);
});

test("absolute links, anchors on the page and code are left as they are", () => {
  const text = [
    "[zod](https://zod.dev) and [mail](mailto:someone@example.invalid) and [below](#the-ir).",
    "`[not](a-link.md)` in code.",
    "```md",
    "[also not](a-link.md)",
    "```",
    "",
  ].join("\n");
  assert.equal(releaseBody(text, "docs/releases/0.1.0.md", "0.1.0"), text);
});

test("the first heading is dropped, since the Release shows its own title", () => {
  assert.equal(releaseBody("# haruspex 0.1.0\n\nText.\n", "docs/releases/0.1.0.md", "0.1.0"), "Text.\n");
});

test("the committed notes for the upcoming release make a body with no relative link left", () => {
  const root = fileURLToPath(new URL("../../../", import.meta.url));
  const props = fs.readFileSync(path.join(root, "Directory.Build.props"), "utf8");
  const version = /<HaruspexUpcomingVersion>([^<]*)</.exec(props)[1];
  const notes = `docs/releases/${version}.md`;
  const body = releaseBody(fs.readFileSync(path.join(root, notes), "utf8"), notes, version);
  const links = [...body.matchAll(/\]\(([^)]+)\)/g)].map((m) => m[1]);
  assert.ok(links.length > 0);
  for (const link of links) assert.match(link, /^https:\/\//, link);
});
