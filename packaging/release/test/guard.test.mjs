// The guard the release workflow runs before it builds anything: over a stand-in repository (Directory.Build.props and the
// release notes) and, for the check that the commit is on main, over a real git repository made for the test.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { guard, onMain } from "../guard.mjs";

const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";
let root;

/** A repository root holding what the guard reads: the upcoming version, and release notes unless `notes` is null. */
function repository(name, { upcoming = "0.1.0", notes = "# haruspex 0.1.0\n\n## Type changes\n\nNone.\n" } = {}) {
  const folder = path.join(root, name);
  fs.mkdirSync(path.join(folder, "docs", "releases"), { recursive: true });
  fs.writeFileSync(
    path.join(folder, "Directory.Build.props"),
    `<Project>\n  <PropertyGroup>\n    <VersionPrefix>0.0.0</VersionPrefix>\n    <HaruspexUpcomingVersion>${upcoming}</HaruspexUpcomingVersion>\n  </PropertyGroup>\n</Project>\n`,
  );
  if (notes !== null) fs.writeFileSync(path.join(folder, "docs", "releases", `${upcoming}.md`), notes);
  return folder;
}

const onMainAlways = () => true;

before(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-guard-"));
});

after(() => fs.rmSync(root, { recursive: true, force: true }));

test("a tag v<the upcoming version> on a commit on main is a release of that version", () => {
  const result = guard({ ref: "refs/tags/v0.1.0", commit, root: repository("good"), isOnMain: onMainAlways });
  assert.deepEqual(result, { version: "0.1.0", notes: "docs/releases/0.1.0.md", publish: true });
});

test("refuses a tag on a commit that isn't on main", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("off-main"), isOnMain: () => false }),
    (error) => error.message.includes(commit) && /main/.test(error.message),
  );
});

test("refuses a tag whose version isn't the upcoming one", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.2.0", commit, root: repository("other"), isOnMain: onMainAlways }),
    /0\.2\.0.*HaruspexUpcomingVersion.*0\.1\.0/s,
  );
});

test("refuses a tag that isn't v and a plain version", () => {
  for (const ref of ["refs/tags/0.1.0", "refs/tags/v0.1.0-rc.1", "refs/tags/v0.1", "refs/tags/version-0.1.0", "refs/heads/main",
    "refs/tags/v0.0.0"]) {
    assert.throws(() => guard({ ref, commit, root: repository(`ref-${ref.replaceAll("/", "-")}`), isOnMain: onMainAlways }),
      /v<major\.minor\.patch>|major\.minor\.patch|0\.0\.0/, ref);
  }
});

test("refuses a release without its notes, or notes without a Type changes section", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("no-notes", { notes: null }), isOnMain: onMainAlways }),
    /docs\/releases\/0\.1\.0\.md/,
  );
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("no-section", { notes: "# haruspex 0.1.0\n" }),
      isOnMain: onMainAlways }),
    /Type changes/,
  );
});

test("a dry run is the upcoming version from any branch, publishes nothing, and still needs the notes", () => {
  // A dry run is how a change to the workflow is tried from a scratch branch before main has it, so the commit need not be on
  // main; everything else is checked as for a release.
  const result = guard({ ref: "refs/heads/scratch", commit, dryRun: true, root: repository("dry"), isOnMain: () => false });
  assert.deepEqual(result, { version: "0.1.0", notes: "docs/releases/0.1.0.md", publish: false });
  assert.throws(
    () => guard({ ref: "refs/heads/scratch", commit, dryRun: true, root: repository("dry-no-notes", { notes: null }),
      isOnMain: onMainAlways }),
    /docs\/releases\/0\.1\.0\.md/,
  );
});

test("the upcoming version must itself be a release's version", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0-rc.1", commit, root: repository("rc", { upcoming: "0.1.0-rc.1" }), isOnMain: onMainAlways }),
    /major\.minor\.patch/,
  );
});

function git(cwd, ...args) {
  const result = spawnSync("git", args, { cwd, encoding: "utf8" });
  assert.equal(result.status, 0, `git ${args.join(" ")}: ${result.stderr}`);
  return result.stdout.trim();
}

test("a commit is on main when origin/main holds it, and not when only another branch does", (t) => {
  if (spawnSync("git", ["--version"]).status !== 0) return t.skip("git isn't installed");
  const repo = path.join(root, "git");
  fs.mkdirSync(repo);
  git(repo, "init", "-q", "-b", "main");
  git(repo, "config", "user.email", "test@example.invalid");
  git(repo, "config", "user.name", "Test");
  git(repo, "config", "commit.gpgsign", "false");
  git(repo, "commit", "-q", "--allow-empty", "-m", "first");
  const first = git(repo, "rev-parse", "HEAD");
  git(repo, "commit", "-q", "--allow-empty", "-m", "second");
  const second = git(repo, "rev-parse", "HEAD");
  // origin/main as a fetch leaves it, at the second commit.
  git(repo, "update-ref", "refs/remotes/origin/main", second);
  git(repo, "switch", "-q", "-c", "elsewhere");
  git(repo, "commit", "-q", "--allow-empty", "-m", "off main");
  const off = git(repo, "rev-parse", "HEAD");

  assert.equal(onMain(first, repo), true);
  assert.equal(onMain(second, repo), true);
  assert.equal(onMain(off, repo), false);
  assert.throws(() => onMain("--output=x", repo), /40 lowercase hex/);
  // Anything git can't answer is an error rather than "not on main": a refusal that names the real cause.
  assert.throws(() => onMain("1111111111111111111111111111111111111111", repo), /git merge-base/);
  git(repo, "update-ref", "-d", "refs/remotes/origin/main");
  assert.throws(() => onMain(first, repo), /origin\/main/);
});
