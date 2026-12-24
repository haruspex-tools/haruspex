// What the release workflow checks before it builds anything (.github/workflows/release.yml): that the tag is v and a
// release's version, that the version is the one the build will accept, that the tagged commit is on main, that CI passed on
// that commit, and that the release has its notes. It prints what the later jobs need, as lines GitHub Actions reads from GITHUB_OUTPUT.
//
//   node packaging/release/guard.mjs --ref <GITHUB_REF> --commit <GITHUB_SHA> [--dry-run]
//
// The release builds and checks each binary, and runs neither the unit tests nor the differential ones: it relies on CI having run
// them on the same commit, so it asks GitHub whether it did (`gh api`, which needs GH_TOKEN with leave to read the repository's runs).
//
// A dry run (the workflow started by hand, from any branch) is the upcoming version, publishes nothing, and need not be on
// main or have passed CI, since it is how a change to the workflow is tried before main has it.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { releaseVersion } from "../npm/version.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));

/**
 * The release a run makes: its version, its notes' path from the repository root, and whether it publishes. Throws, naming
 * what is wrong, for anything that must not be released. `isOnMain` says whether a commit is on main, and `runsOf` gives CI's
 * runs of it; the tests give stand-ins.
 */
export function guard({ ref, commit, dryRun = false, root = path.resolve(here, "..", ".."), isOnMain = onMain, runsOf = ciRuns }) {
  const upcoming = upcomingVersion(root);

  let version;
  if (dryRun) {
    version = releaseVersion(upcoming);
  } else {
    const tag = /^refs\/tags\/v(?<version>.*)$/.exec(ref ?? "");
    if (!tag) throw new Error(`a release is made from a tag v<major.minor.patch>, such as v0.1.0, and this run is for ${ref}`);
    version = releaseVersion(tag.groups.version);
    // The build refuses any other version (Haruspex.Cli.csproj), but only after a runner has been started for each platform;
    // this says so first, and before anything is built.
    if (version !== upcoming) {
      throw new Error(
        `the tag is v${version}, and HaruspexUpcomingVersion in Directory.Build.props is ${upcoming}: a release is the ` +
          "version that property names. Tag that version, or change the property on main first.",
      );
    }
    // Whoever may push a tag may push it on any commit, a branch no one reviewed included; only main is released.
    if (!isOnMain(commit)) {
      throw new Error(`${commit}, which v${version} tags, isn't on main, and only a commit on main is released`);
    }
    checkCi(commit, version, runsOf);
  }

  const notes = `docs/releases/${version}.md`;
  const file = path.join(root, ...notes.split("/"));
  if (!fs.existsSync(file)) throw new Error(`the release's notes, ${notes}, aren't there; they are the GitHub Release's text`);
  // The ledger of type changes reads this section (docs/versioning.md, "How you find out"), so every release has one.
  if (!/^## Type changes$/m.test(fs.readFileSync(file, "utf8"))) {
    throw new Error(`${notes} has no "## Type changes" section, which every release's notes have, even to say there are none`);
  }
  return { version, notes, publish: !dryRun };
}

/** The events whose runs test the commit as it is. A pull request's run tests its merge with main, which is another commit. */
const testsTheCommit = ["push", "workflow_dispatch", "schedule"];

/**
 * Refuses a commit that no run of CI has passed on, saying what to do. One run that passed is enough, whatever another did: the tests
 * are the commit's own, and a failure on it before or after is one that running it again got past.
 */
export function checkCi(commit, version, runsOf) {
  const runs = runsOf(commit).filter((r) => r.head_sha === commit && testsTheCommit.includes(r.event));
  if (runs.some((r) => r.status === "completed" && r.conclusion === "success")) return;

  const again = `Then run this release's failed job again, from its own page ("Re-run failed jobs"): the tag v${version} can stay.`;
  const failed = runs.find((r) => r.status === "completed" && r.conclusion !== "cancelled");
  if (failed) {
    throw new Error(
      `CI failed on ${commit}, which v${version} tags (${failed.conclusion}, ${failed.html_url}). If the commit isn't at fault, run ` +
        `CI's failed jobs again. ${again} If it is, delete the tag, mend main and tag the commit that mends it.`,
    );
  }
  const running = runs.find((r) => r.status !== "completed");
  if (running) throw new Error(`CI hasn't finished on ${commit}, which v${version} tags (${running.html_url}). Wait until it passes. ${again}`);
  if (runs.length > 0) {
    throw new Error(`CI was cancelled on ${commit}, which v${version} tags (${runs[0].html_url}), so nothing says it passes: run it again. ${again}`);
  }
  throw new Error(
    `there is no CI run of ${commit}, which v${version} tags, on main; a pull request's run doesn't count, since it tests a merge. If it ` +
      `is main's latest commit, start one with "gh workflow run CI --ref main" and wait until it passes. ${again} If it isn't, delete the ` +
      "tag, and tag a commit CI passed on.",
  );
}

/**
 * CI's runs of a commit, as GitHub's API gives them. Anything but an answer that lists them is an error, never "none failed": without a
 * token, or with one that may not read them, a release is refused. `run` runs a command; the tests give a stand-in.
 */
export function ciRuns(commit, run = (command, args) => spawnSync(command, args, { encoding: "utf8" })) {
  checkSha(commit);
  // gh fills in {owner} and {repo} from GH_REPO, or from the checkout's remote.
  const result = run("gh", ["api", "--method", "GET", `repos/{owner}/{repo}/actions/workflows/ci.yml/runs?head_sha=${commit}&per_page=100`]);
  if (result.status !== 0) {
    throw new Error(`gh api didn't say whether CI passed on ${commit}; it needs GH_TOKEN, with leave to read this repository's runs:\n${result.stderr ?? ""}${result.error ?? ""}`);
  }
  let runs;
  try {
    runs = JSON.parse(result.stdout)?.workflow_runs;
  } catch {
    // Said below, as for any other answer without the runs.
  }
  if (!Array.isArray(runs)) throw new Error(`GitHub didn't answer with the runs of CI on ${commit}, but with: ${result.stdout.slice(0, 200)}`);
  return runs;
}

/** Refuses anything but a commit's whole SHA, first, so that nothing given as a commit reaches another program as an option. */
function checkSha(commit) {
  if (!/^[0-9a-f]{40}$/.test(commit ?? "")) throw new Error(`expected a commit as 40 lowercase hex digits, not ${JSON.stringify(commit)}`);
}

/** The version the next release will carry, from Directory.Build.props. */
function upcomingVersion(root) {
  const props = fs.readFileSync(path.join(root, "Directory.Build.props"), "utf8");
  const found = /<HaruspexUpcomingVersion>([^<]*)<\/HaruspexUpcomingVersion>/.exec(props);
  if (!found) throw new Error("Directory.Build.props names no HaruspexUpcomingVersion");
  return found[1].trim();
}

/**
 * Whether `commit` is on main as the remote has it: an ancestor of `origin/main`, or that commit itself. The workflow fetches
 * main first. Anything git can't answer (a commit or an `origin/main` it hasn't got) is an error, not a "no".
 */
export function onMain(commit, cwd = process.cwd()) {
  checkSha(commit);
  const result = spawnSync("git", ["merge-base", "--is-ancestor", commit, "refs/remotes/origin/main"], { cwd, encoding: "utf8" });
  if (result.status === 0) return true;
  if (result.status === 1) return false;
  throw new Error(
    `git merge-base --is-ancestor ${commit} origin/main failed; fetch main as origin/main first:\n${result.stderr}${result.error ?? ""}`,
  );
}

function main() {
  const { values } = parseArgs({
    options: {
      ref: { type: "string" },
      commit: { type: "string" },
      "dry-run": { type: "boolean", default: false },
    },
  });
  const release = guard({ ref: values.ref, commit: values.commit, dryRun: values["dry-run"] });
  console.log(`version=${release.version}`);
  console.log(`notes=${release.notes}`);
  console.log(`publish=${release.publish}`);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  } catch (error) {
    console.error(`guard: ${error.message}`);
    process.exitCode = 1;
  }
}
