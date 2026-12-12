import { test } from "node:test";
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { buildSite, redirectPage, releaseTags, repository } from "../build.mjs";

// An invented repository, made in a temporary folder: git with no user settings, so that a signing key or a hook of the
// machine's can't change what it holds.
function repo(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-site-"));
  const none = path.join(root, "no-config");
  const env = { ...process.env, GIT_CONFIG_GLOBAL: none, GIT_CONFIG_SYSTEM: none };
  const git = (...args) =>
    execFileSync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", ...args], { cwd: path.join(root, "repo"), env, stdio: "pipe" });
  fs.mkdirSync(path.join(root, "repo"));
  git("init", "-q", "-b", "main");
  const put = (contents) => {
    for (const [file, text] of Object.entries(contents)) {
      const full = path.join(root, "repo", ...file.split("/"));
      if (text === null) fs.rmSync(full);
      else {
        fs.mkdirSync(path.dirname(full), { recursive: true });
        fs.writeFileSync(full, text);
      }
    }
    git("add", "-A");
    git("commit", "-q", "-m", "files");
  };
  put(files);
  return { root, checkout: path.join(root, "repo"), out: path.join(root, "site"), git, put };
}

/** A schema's text: the `$id` at `at` (`main/haruspex.schema.json`), and a title that says which copy of it this is. */
const schema = (at, title) => `{"$id":"https://haruspex.tools/schemas/${at}","title":"${title}"}\n`;

const base = {
  "schemas/haruspex.schema.json": schema("main/haruspex.schema.json", "config at 1.2.3"),
  "schemas/haruspex.output.schema.json": schema("main/haruspex.output.schema.json", "report at 1.2.3"),
  "schemas/ir/0.29.schema.json": schema("ir/0.29.schema.json", "ir 0.29 at 1.2.3"),
  "schemas/ir/README.md": "# Not a schema\n",
  "docs/README.md": "# Docs\n",
  "docs/configuration.md": "# Configuration\n",
  "docs/diagnostics/README.md": "# Codes\n",
  "docs/diagnostics/HAR2009.md": "# HAR2009\n",
  "docs/reasons/README.md": "# Reasons\n",
  "docs/reasons/count-overflow.md": "# count-overflow\n",
};

const read = (site, file) => fs.readFileSync(path.join(site.out, ...file.split("/")), "utf8");

test("main's schemas, a release tag's own schemas, and every IR schema either holds", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  site.git("tag", "-a", "-m", "annotated", "v1.3.0");
  site.git("tag", "v2.0.0-rc.1");
  site.git("tag", "not-a-release");
  site.put({
    "schemas/haruspex.schema.json": schema("main/haruspex.schema.json", "config on main"),
    "schemas/ir/0.29.schema.json": schema("ir/0.29.schema.json", "ir 0.29 on main"),
    "schemas/ir/0.30.schema.json": schema("ir/0.30.schema.json", "ir 0.30 on main"),
  });
  // main loses 0.29's schema after the tag: the site still serves the one the release published.
  site.put({ "schemas/ir/0.29.schema.json": null });

  const written = buildSite(site.checkout, site.out);

  assert.deepEqual(written, [
    "diagnostics/HAR2009/index.html",
    "diagnostics/index.html",
    "docs/configuration/index.html",
    "docs/index.html",
    "index.html",
    "reasons/count-overflow/index.html",
    "reasons/index.html",
    "schemas/ir/0.29.schema.json",
    "schemas/ir/0.30.schema.json",
    "schemas/main/haruspex.output.schema.json",
    "schemas/main/haruspex.schema.json",
    "schemas/v1.2.3/haruspex.output.schema.json",
    "schemas/v1.2.3/haruspex.schema.json",
    "schemas/v1.3.0/haruspex.output.schema.json",
    "schemas/v1.3.0/haruspex.schema.json",
  ]);
  assert.equal(read(site, "schemas/main/haruspex.schema.json"), schema("main/haruspex.schema.json", "config on main"));
  assert.equal(read(site, "schemas/v1.2.3/haruspex.schema.json"), schema("v1.2.3/haruspex.schema.json", "config at 1.2.3"));
  assert.equal(read(site, "schemas/ir/0.29.schema.json"), schema("ir/0.29.schema.json", "ir 0.29 at 1.2.3"));
  assert.equal(read(site, "schemas/ir/0.30.schema.json"), schema("ir/0.30.schema.json", "ir 0.30 on main"));
});

test("main's IR schema is served where a tag holds another of the same version", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  site.put({ "schemas/ir/0.29.schema.json": schema("ir/0.29.schema.json", "ir 0.29 on main") });

  buildSite(site.checkout, site.out);

  assert.equal(read(site, "schemas/ir/0.29.schema.json"), schema("ir/0.29.schema.json", "ir 0.29 on main"));
});

/** Every schema under `schemas` in the built site: its address there, and the `$id` it carries. */
function served(site, written) {
  return written.filter((file) => file.startsWith("schemas/")).map((file) => [`https://haruspex.tools/${file}`, JSON.parse(read(site, file)).$id]);
}

test("every schema served names its own address, whichever way its tag's file says it", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  // v1.10.0's own file names its own address; its report names main's, as v1.2.3's files do.
  site.put({ "schemas/haruspex.schema.json": schema("v1.10.0/haruspex.schema.json", "config at 1.10.0") });
  site.git("tag", "v1.10.0");
  site.put({ "schemas/haruspex.schema.json": schema("main/haruspex.schema.json", "config on main") });

  const all = served(site, buildSite(site.checkout, site.out));

  assert.equal(all.length, 7);
  for (const [address, id] of all) assert.equal(id, address);
  assert.equal(read(site, "schemas/v1.2.3/haruspex.schema.json"), schema("v1.2.3/haruspex.schema.json", "config at 1.2.3"));
  assert.equal(read(site, "schemas/v1.10.0/haruspex.schema.json"), schema("v1.10.0/haruspex.schema.json", "config at 1.10.0"));
  assert.equal(read(site, "schemas/v1.10.0/haruspex.output.schema.json"), schema("v1.10.0/haruspex.output.schema.json", "report at 1.2.3"));
});

test("a tag's schema that names another address fails the build, saying what to do", (t) => {
  for (const at of ["v1.2.4/haruspex.schema.json", "main/haruspex.output.schema.json"]) {
    const site = repo({ ...base, "schemas/haruspex.schema.json": schema(at, "config") });
    t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
    site.git("tag", "v1.2.3");
    site.put({ "schemas/haruspex.schema.json": base["schemas/haruspex.schema.json"] });

    assert.throws(
      () => buildSite(site.checkout, site.out),
      (e) => [at, "schemas/haruspex.schema.json at the tag v1.2.3", "site/schema-id.mjs", "new release"].every((part) => e.message.includes(part)),
    );
  }
});

test("main's schema that names a release, and an IR schema that names another version, fail the build", (t) => {
  for (const [file, at] of [
    ["schemas/haruspex.schema.json", "v1.2.3/haruspex.schema.json"],
    ["schemas/ir/0.29.schema.json", "ir/0.30.schema.json"],
  ]) {
    const site = repo({ ...base, [file]: schema(at, "wrong") });
    t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));

    assert.throws(() => buildSite(site.checkout, site.out), (e) => e.message.includes(at) && e.message.includes(`${file} on main`));
  }
});

test("a tag's IR schema that main dropped is held to its own address too", (t) => {
  const site = repo({ ...base, "schemas/ir/0.28.schema.json": schema("ir/0.29.schema.json", "wrong") });
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  site.put({ "schemas/ir/0.28.schema.json": null });

  assert.throws(() => buildSite(site.checkout, site.out), /schemas\/ir\/0\.28\.schema\.json at the tag v1\.2\.3/);
});

test("a tag from before the schemas existed adds nothing", (t) => {
  const site = repo({ "README.md": "# Early\n" });
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v0.0.1");
  site.put(base);

  const written = buildSite(site.checkout, site.out);

  assert.equal(written.filter((f) => f.startsWith("schemas/v")).length, 0);
});

test("each page leads to its Markdown on main, in the repository", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));

  buildSite(site.checkout, site.out);

  const target = (file) => read(site, file).match(/<meta http-equiv="refresh" content="0; url=([^"]+)">/)[1];
  assert.equal(target("diagnostics/HAR2009/index.html"), `${repository}/blob/main/docs/diagnostics/HAR2009.md`);
  assert.equal(target("diagnostics/index.html"), `${repository}/blob/main/docs/diagnostics/README.md`);
  assert.equal(target("reasons/count-overflow/index.html"), `${repository}/blob/main/docs/reasons/count-overflow.md`);
  assert.equal(target("docs/configuration/index.html"), `${repository}/blob/main/docs/configuration.md`);
  assert.equal(target("index.html"), repository);
  assert.equal(repository, "https://github.com/haruspex-tools/haruspex");
});

test("a page a release holds that main has dropped leads to the newest release that holds it", (t) => {
  const site = repo({ ...base, "docs/old-name.md": "# Old\n", "docs/reasons/withdrawn.md": "# Withdrawn\n" });
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  site.put({ "docs/reasons/withdrawn.md": "# Withdrawn, reworded\n" });
  site.git("tag", "v1.10.0");
  site.put({ "docs/old-name.md": null, "docs/new-name.md": "# New\n", "docs/reasons/withdrawn.md": null });

  const written = buildSite(site.checkout, site.out);

  const target = (file) => read(site, file).match(/<meta http-equiv="refresh" content="0; url=([^"]+)">/)[1];
  assert.equal(target("docs/new-name/index.html"), `${repository}/blob/main/docs/new-name.md`);
  assert.equal(target("docs/old-name/index.html"), `${repository}/blob/v1.10.0/docs/old-name.md`);
  // v1.10.0 is newer than v1.2.3, though it sorts before it as text.
  assert.equal(target("reasons/withdrawn/index.html"), `${repository}/blob/v1.10.0/docs/reasons/withdrawn.md`);
  assert.equal(target("docs/configuration/index.html"), `${repository}/blob/main/docs/configuration.md`);
  assert.ok(written.includes("docs/old-name/index.html"));
});

test("a shallow clone is refused, since it may not hold the release tags", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  site.put({ "docs/later.md": "# Later\n" });
  const shallow = path.join(site.root, "shallow");
  execFileSync("git", ["clone", "-q", "--depth", "1", "--no-tags", `file://${site.checkout}`, shallow], { stdio: "pipe" });

  assert.throws(() => buildSite(shallow, site.out), /shallow/);
  assert.equal(fs.existsSync(site.out), false);
});

test("a git error other than a missing folder is not taken for a tag without schemas", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  // The tag's tree object is lost: git fails to read it, which must fail the build rather than leave the release out.
  const tree = execFileSync("git", ["-C", site.checkout, "rev-parse", "v1.2.3:schemas"], { encoding: "utf8" }).trim();
  site.put({ "schemas/haruspex.schema.json": schema("main/haruspex.schema.json", "config on main") });
  fs.rmSync(path.join(site.checkout, ".git", "objects", tree.slice(0, 2), tree.slice(2)));

  assert.throws(() => buildSite(site.checkout, site.out));
});

test("a tag whose root tree is lost fails the build rather than dropping the release", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  site.git("tag", "v1.2.3");
  // Only the tag's root tree is lost: rev-parse of tag:schemas can't tell that from a missing folder.
  const root = execFileSync("git", ["-C", site.checkout, "rev-parse", "v1.2.3^{tree}"], { encoding: "utf8" }).trim();
  site.put({ "schemas/haruspex.schema.json": schema("main/haruspex.schema.json", "config on main") });
  fs.rmSync(path.join(site.checkout, ".git", "objects", root.slice(0, 2), root.slice(2)));

  assert.throws(() => buildSite(site.checkout, site.out));
});

test("the site is built only into a new folder", (t) => {
  const site = repo(base);
  t.after(() => fs.rmSync(site.root, { recursive: true, force: true }));
  fs.mkdirSync(site.out);

  assert.throws(() => buildSite(site.checkout, site.out), /already exists/);
});

test("only a tag of a version with no suffix is a release", () => {
  assert.deepEqual(releaseTags(["v1.2.3", "v0.10.0", "1.2.3", "v1.2", "v1.2.3-rc.1", "v01.2.3", "latest", ""]), ["v1.2.3", "v0.10.0"]);
});

test("a redirect page's text is escaped", () => {
  const html = redirectPage('a "b" <c>', "https://example.invalid/?a=1&b=2");
  assert.match(html, /<title>a &quot;b&quot; &lt;c&gt;<\/title>/);
  assert.match(html, /url=https:\/\/example\.invalid\/\?a=1&amp;b=2"/);
});
