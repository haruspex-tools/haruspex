// What the release workflow checks before it builds anything (.github/workflows/release.yml): that the tag is v and a
// release's version, that the version is the one the build will accept, that the tagged commit is on main, and that the
// release has its notes. It prints what the later jobs need, as lines GitHub Actions reads from GITHUB_OUTPUT.
//
//   node packaging/release/guard.mjs --ref <GITHUB_REF> --commit <GITHUB_SHA> [--dry-run]
//
// A dry run (the workflow started by hand, from any branch) is the upcoming version, publishes nothing, and need not be on
// main, since it is how a change to the workflow is tried before main has it.
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { releaseVersion } from "../npm/version.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));

/**
 * The release a run makes: its version, its notes' path from the repository root, and whether it publishes. Throws, naming
 * what is wrong, for anything that must not be released. `isOnMain` says whether a commit is on main; the tests give a
 * stand-in.
 */
export function guard({ ref, commit, dryRun = false, root = path.resolve(here, "..", ".."), isOnMain = onMain }) {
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
  // Checked first, so that nothing given as a commit reaches git as an option.
  if (!/^[0-9a-f]{40}$/.test(commit ?? "")) throw new Error(`expected a commit as 40 lowercase hex digits, not ${JSON.stringify(commit)}`);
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
