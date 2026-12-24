// The guard the release workflow runs before it builds anything: over a stand-in repository (Directory.Build.props and the
// release notes) and, for the check that the commit is on main, over a real git repository made for the test.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { checkCi, ciJobs, ciRuns, guard, onMain } from "../guard.mjs";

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

/** A CI run as GitHub's API gives one, of the commit unless told otherwise. */
const run = (conclusion, { event = "push", sha = commit, status = conclusion ? "completed" : "in_progress" } = {}) => ({
  head_sha: sha,
  event,
  status,
  conclusion,
  id: 7,
  html_url: `https://github.example/runs/${event}-${conclusion ?? status}`,
});
/** A job of a run as GitHub's API gives one; one that never got a machine has no runner's name and no steps. */
const job = (name, conclusion, runner = "GitHub Actions 1") => ({ name, status: "completed", conclusion, runner_name: runner, steps: runner ? [{}] : [] });
const passed = () => [run("success")];

before(() => {
  root = fs.mkdtempSync(path.join(os.tmpdir(), "haruspex-guard-"));
});

after(() => fs.rmSync(root, { recursive: true, force: true }));

test("a tag v<the upcoming version> on a commit on main is a release of that version", () => {
  const result = guard({ ref: "refs/tags/v0.1.0", commit, root: repository("good"), isOnMain: onMainAlways, runsOf: passed });
  assert.deepEqual(result, { version: "0.1.0", notes: "docs/releases/0.1.0.md", publish: true });
});

test("refuses a tag on a commit that isn't on main", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("off-main"), isOnMain: () => false, runsOf: passed }),
    (error) => error.message.includes(commit) && /main/.test(error.message),
  );
});

test("refuses a tag whose version isn't the upcoming one", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.2.0", commit, root: repository("other"), isOnMain: onMainAlways, runsOf: passed }),
    /0\.2\.0.*HaruspexUpcomingVersion.*0\.1\.0/s,
  );
});

test("refuses a tag that isn't v and a plain version", () => {
  for (const ref of ["refs/tags/0.1.0", "refs/tags/v0.1.0-rc.1", "refs/tags/v0.1", "refs/tags/version-0.1.0", "refs/heads/main",
    "refs/tags/v0.0.0"]) {
    assert.throws(() => guard({ ref, commit, root: repository(`ref-${ref.replaceAll("/", "-")}`), isOnMain: onMainAlways, runsOf: passed }),
      /v<major\.minor\.patch>|major\.minor\.patch|0\.0\.0/, ref);
  }
});

test("refuses a release without its notes, or notes without a Type changes section", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("no-notes", { notes: null }), isOnMain: onMainAlways, runsOf: passed }),
    /docs\/releases\/0\.1\.0\.md/,
  );
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0", commit, root: repository("no-section", { notes: "# haruspex 0.1.0\n" }),
      isOnMain: onMainAlways, runsOf: passed }),
    /Type changes/,
  );
});

test("a dry run is the upcoming version from any branch, publishes nothing, and still needs the notes", () => {
  // A dry run is how a change to the workflow is tried from a scratch branch before main has it, so the commit need not be on
  // main; everything else is checked as for a release.
  const result = guard({ ref: "refs/heads/scratch", commit, dryRun: true, root: repository("dry"), isOnMain: () => false, runsOf: passed });
  assert.deepEqual(result, { version: "0.1.0", notes: "docs/releases/0.1.0.md", publish: false });
  assert.throws(
    () => guard({ ref: "refs/heads/scratch", commit, dryRun: true, root: repository("dry-no-notes", { notes: null }),
      isOnMain: onMainAlways, runsOf: passed }),
    /docs\/releases\/0\.1\.0\.md/,
  );
});

test("the upcoming version must itself be a release's version", () => {
  assert.throws(
    () => guard({ ref: "refs/tags/v0.1.0-rc.1", commit, root: repository("rc", { upcoming: "0.1.0-rc.1" }), isOnMain: onMainAlways, runsOf: passed }),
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

const tagged = (name, runs, jobs = [job("Lint", "success"), job("Test", "failure")]) =>
  guard({ ref: "refs/tags/v0.1.0", commit, root: repository(name), isOnMain: onMainAlways, runsOf: () => runs, jobsOf: () => jobs });

test("a tag is refused unless CI passed on exactly its commit, saying what to do for each way it hasn't", () => {
  assert.throws(() => tagged("ci-none", []), (e) => e.message.includes(commit) && /no CI run.*gh workflow run CI --ref main/s.test(e.message));
  assert.throws(() => tagged("ci-running", [run(null)]), /hasn't finished.*push-in_progress.*Re-run/s);
  assert.throws(() => tagged("ci-queued", [run(null, { status: "queued" })]), /hasn't finished/);
  assert.throws(() => tagged("ci-failed", [run("failure")]), /didn't pass.*push-failure/s);
  assert.throws(() => tagged("ci-timed-out", [run("timed_out")]), /timed_out.*push-timed_out/s);
  assert.throws(() => tagged("ci-cancelled", [run("cancelled")]), /didn't pass.*push-cancelled/s);
  // Of several, the one still running says more than one that was cancelled for it, and a failure more than either.
  assert.throws(() => tagged("ci-both", [run("cancelled"), run(null)]), /hasn't finished/);
  assert.throws(() => tagged("ci-all", [run(null), run("cancelled"), run("failure")]), /push-failure/);
});

test("a run GitHub had no machine for names the jobs that never ran, and says to run them again and keep the tag", () => {
  // The run's own conclusion is a failure, or a cancellation, by what else was running; the job's is "cancelled" either way.
  const jobs = [job("Test (ubuntu)", "success"), job("Test (macos)", "cancelled", ""), job("Native (osx-arm64)", "cancelled", null),
    job("Pack", "skipped", "")];
  for (const conclusion of ["failure", "cancelled"]) {
    assert.throws(() => tagged(`ci-no-machine-${conclusion}`, [run(conclusion)], jobs), (e) => {
      assert.match(e.message, /Test \(macos\) \(cancelled before it started\), Native \(osx-arm64\) \(cancelled before it started\)/);
      assert.match(e.message, /gh run rerun 7 --failed/);
      assert.match(e.message, /the tag v0\.1\.0 can stay/);
      // Neither a job that passed nor one skipped because of another is to be looked at, and no job says the commit is at fault.
      assert.doesNotMatch(e.message, /ubuntu|Pack|delete the tag/);
      return true;
    });
  }
});

test("a job that ran and didn't pass may be the commit's own fault, and the message says what to do then", () => {
  const jobs = [job("Test (ubuntu)", "failure"), job("Test (macos)", "cancelled", ""), job("Native", "cancelled")];
  assert.throws(() => tagged("ci-at-fault", [run("failure")], jobs),
    /Test \(ubuntu\) \(failure\), Test \(macos\) \(cancelled before it started\), Native \(cancelled\).*gh run rerun 7 --failed.*delete the tag/s);
  // A run may fail with no job to name, as when its file can't be read.
  assert.throws(() => tagged("ci-no-jobs", [run("startup_failure")], []), /startup_failure.*names no job.*"gh run rerun 7", .*delete the tag/s);
});

test("a run's jobs are asked for by its id, and no answer is a refusal that still names the run", () => {
  const asked = [];
  const answer = (result) => (command, args) => (asked.push([command, ...args].join(" ")), result);
  const failed = run("failure");
  assert.deepEqual(ciJobs(failed, answer({ status: 0, stdout: JSON.stringify({ jobs: [job("Test", "failure")] }) })), [job("Test", "failure")]);
  assert.match(asked[0], /^gh api .*actions\/runs\/7\/jobs\?per_page=100$/);
  assert.throws(() => ciJobs(failed, answer({ status: 1, stdout: "", stderr: "HTTP 502" })), /push-failure.*HTTP 502/s);
  assert.throws(() => ciJobs(failed, answer({ status: 0, stdout: "{}" })), /didn't answer with the jobs.*push-failure/s);
});

test("CI passed where any run of the commit did, by a push, by hand or on the schedule", () => {
  for (const event of ["push", "workflow_dispatch", "schedule"]) {
    assert.equal(tagged(`ci-${event}`, [run("failure"), run("success", { event })]).publish, true, event);
  }
});

test("a pull request's run doesn't count, since it tests a merge, nor does another commit's", () => {
  assert.throws(() => tagged("ci-pr", [run("success", { event: "pull_request" })]), /no CI run/);
  assert.throws(() => tagged("ci-other", [run("success", { sha: "1".repeat(40) })]), /no CI run/);
});

test("a dry run doesn't ask about CI", () => {
  const runsOf = () => assert.fail("asked");
  assert.equal(guard({ ref: "refs/heads/scratch", commit, dryRun: true, root: repository("dry-ci"), runsOf }).publish, false);
});

test("the runs are asked for by the commit, and no answer is a refusal rather than a pass", () => {
  const asked = [];
  const answer = (result) => (command, args) => (asked.push([command, ...args].join(" ")), result);
  assert.deepEqual(ciRuns(commit, answer({ status: 0, stdout: JSON.stringify({ total_count: 1, workflow_runs: passed() }) })), passed());
  assert.match(asked[0], new RegExp(`^gh api .*actions/workflows/ci\\.yml/runs\\?head_sha=${commit}&per_page=100$`));
  assert.throws(() => ciRuns(commit, answer({ status: 4, stdout: "", stderr: "set the GH_TOKEN environment variable" })), /GH_TOKEN/);
  assert.throws(() => ciRuns(commit, answer({ status: null, error: new Error("spawn gh ENOENT") })), /ENOENT/);
  for (const stdout of ["", "null", "{}", '{"workflow_runs":null}']) {
    assert.throws(() => ciRuns(commit, answer({ status: 0, stdout })), /didn't answer with the runs/, stdout);
  }
  assert.throws(() => ciRuns("--input=x", answer({ status: 0, stdout: "{}" })), /40 lowercase hex/);
  assert.throws(() => checkCi(commit, "0.1.0", () => { throw new Error("no answer"); }), /no answer/);
});
