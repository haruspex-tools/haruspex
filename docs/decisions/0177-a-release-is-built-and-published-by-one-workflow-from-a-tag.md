# A release is built and published by one workflow, from a tag on main

**Date:** 6 Dec 2026

**Decision.** A release is made by pushing a tag `v<version>` on a commit on `main`. One workflow,
[`release.yml`](../../.github/workflows/release.yml), then checks the tag, builds every platform's binary as a release, and
publishes them in two places: a GitHub Release, and npm. Nothing is published from anywhere else, and no secret is stored.

- **The tag is checked before anything is built** ([`guard.mjs`](../../packaging/release/guard.mjs)): it is `v` and a plain
  `major.minor.patch`, that version is `<HaruspexUpcomingVersion>` (the only version the build will make a release of), the commit
  is on `main`, CI has passed on that commit, and the release has its notes, `docs/releases/<version>.md`, with a "Type changes" section.
- **The release is built by CI's own jobs.** The native binaries, the npm tarballs and their install on each platform are a
  reusable workflow, [`build.yml`](../../.github/workflows/build.yml), which CI calls for a preview and the release workflow
  calls with the release's version. Each binary must say `<version>+<commit>` before it is kept, and the pack script refuses
  one that doesn't ([`version.mjs`](../../packaging/npm/version.mjs)).
- **npm is published first, then the attestations are made and the GitHub Release created.** The npm job is the only one in
  the environment `release`, whose required reviewer is the maintainer, so a release asks for one approval, before anything
  of it is published, and a run declined leaves nothing behind.
- **The GitHub Release holds** an archive per platform with the binary and its licences, an SPDX bill of materials and the
  SHA-256 of each file, and the notes as its text. It is created as a draft and published once every file is there.
- **Every binary, archive and npm tarball has a provenance attestation**, made by GitHub's `actions/attest` in a job of its own,
  and the bill of materials is attested against the binaries and archives. It is the release's one new dependency, accepted
  by the maintainer on 6 Dec 2026 ("Yes, accept it"): GitHub's own, under the MIT licence, and the action its two wrappers
  (`attest-build-provenance` and `attest-sbom`) call, so one pin rather than three.
- **npm is published by trusted publishing**: npm accepts the workflow's OIDC token for the six packages whose policy names this
  repository, the workflow's file and the environment `release`, and makes their provenance from it. The platform packages go
  first and `haruspex` last ([`publish.mjs`](../../packaging/npm/publish.mjs)), and a version already published from the same
  tarball is skipped, so a release that failed part way is finished by running its failed jobs again.
- **Run by hand, the workflow is always a dry run**: it builds, checks and assembles everything from any branch, and has npm
  report what it would publish, but attests nothing, creates no Release and publishes nothing. Whether a run publishes follows
  from its event, never from an input.
- **Least privilege:** the workflow grants nothing by default. Only the attestation job may write attestations and ask for an
  OIDC token, only the Release job may write the repository's contents, and only the npm job may ask for a token npm accepts.
  `ReleaseWorkflowTests` holds the file to this.

**Context.** Before this, CI built previews only: no binary it made was a release, the pack script knew only a preview's
version, and no workflow published anything. Packaging chose npm first, with the binaries on a GitHub Release carrying
provenance and a bill of materials, and publishing by trusted publishing with no stored secret
([decision 0061](0061-the-npm-packages-are-haruspex-and-a-scope-per-platform.md) names the packages).

**The bill of materials is written, not scanned.** [`sbom.mjs`](../../packaging/release/sbom.mjs) writes it from what the build
already records and checks: the libraries the command's lock file resolves, each with the licence its package states and the
SHA-512 of its `.nupkg`, and the runtime and compiler each binary was built with, named by the licence folders the publish lays out
beside it. A scanner (Syft, or Microsoft's SBOM tool) would be a downloaded program in a job of the release, reading a Native
AOT binary that records none of this, to find what the lock file already says. The script refuses a binary whose licence
folders and the lock file's libraries differ, so the bill lists exactly the libraries the publish shipped with their notices.

What it doesn't cover: the parts of a Native AOT binary that come from the machine it was linked on rather than from a
package, such as the C runtime's startup files and any static library of the platform's toolchain (on Linux, glibc's and
clang's; on Windows, the C++ build tools'; on macOS, Xcode's). They are named only by the runner image each binary was built
on, which `build.yml` names. The runtime pack and the compiler package are listed by name and version, without a licence
expression or a checksum, since their packages aren't restored where the bill is written; their licence texts are in the archive beside
the binary. The document written for a linux-x64 binary built as a release was checked against SPDX 2.3's JSON Schema on 6 Dec 2026;
the tests check its structure and its parts, not the schema, which would be a new dependency.

**Amended** (24 Dec 2026). Each library's checksum was the lock file's content hash, which is not the hash of the file nuget.org serves:
NuGet takes it over the package without its signature, so for a signed package the two differ, and a reader who checked a download
against the bill would have found it wrong. It is now the SHA-512 of the `.nupkg` itself, read where the restore put it, and the
script refuses a package that isn't there.

**Amended** (24 Dec 2026). The guard now refuses a commit CI hasn't passed on. The release repeats CI's native, pack and install jobs and
nothing else: not the unit tests, nor the differential tests that hold every claim to a real server. It rested on `main` being green
without asking, so a tag on a commit whose CI failed, or hadn't finished, would have been released. The guard asks GitHub for the
runs of `ci.yml` on exactly that commit, and one that passed is enough; a pull request's doesn't count, since it tests a merge. No
answer is a refusal. The refusal names the jobs that didn't pass and how to run them again, since a run whose only trouble is a job GitHub
had no machine for ends as failed or cancelled like any other. It is refused all the same: what that job would have tested, nothing has. A dry run doesn't ask. The alternative, running the tests again in the release, would take as long as CI and
could fail a release for a slow runner, on a commit already known to pass.

**What the workflow can't guard.** npm's policy names the workflow's file, not the commit the file is read from, and anyone who
may push a branch may run a workflow edited there. So the guard in the workflow doesn't stop a copy of the workflow without it.
That is the environment's job, for npm: `release` admits only tags `v*` and waits for the maintainer's approval, and the npm
policy names it. A tag pushed on a commit no one reviewed is refused by the guard; a workflow edited to skip the guard can't
publish to npm without the environment. It holds npm alone. The same edited workflow, run by a tag on its commit, could still
make attestations and a GitHub Release under this repository, since anyone who may push a tag may give a workflow those
permissions; whether that happens rests on who may push tags. Only a ruleset on tags `v*` would stop it, and the repository
has none (decided 26 Nov 2026, to keep the maintainer's work in one place). The attestations say which commit and ref made
them, so `gh attestation verify` with `--source-ref refs/tags/v<version>` and the workflow's path checks what a file was
built from.

**Alternatives.**

- **A composite action shared by CI and the release, rather than a reusable workflow:** it holds steps but not a job's matrix or
  runner, so each caller would keep its own list of platforms, and the release's could drift from what CI builds on every pull
  request.
- **Build the release in CI, and publish from a second workflow triggered by CI's success:** two files whose link is an event,
  and a publish that runs with the permissions of whatever run triggered it.
- **An input to the hand-run workflow that turns publishing on:** a run from a tag would take that tag's file anyway, so it
  retries nothing that running failed jobs again doesn't, and an input set wrong publishes.
- **The environment on the attestation and Release jobs too**, with npm last: nothing would be published before approval
  either, but a run would ask for three approvals, one for each job as it is reached, and it would hold an edited workflow no
  better, since the edit can leave the environment out.
- **npm's staged publishing**, where each version waits for the maintainer to approve it on npmjs.com: the order in which
  `haruspex` and its platform packages become installable would then rest on the order they are approved, not on the workflow.
  The environment's approval is asked once, before anything is published.

**Reason.** A release made by one workflow from a tag, whose binaries are built and checked by the jobs CI
runs, on a commit whose own CI run passed, is made of what CI tested, and leaves a record anyone can check: the attestations name the workflow and the commit, and npm's provenance the same.

**See also:** [`packaging/npm/README.md`, "A release"](../../packaging/npm/README.md#a-release), for what the maintainer does;
[`docs/releases`](../releases/README.md), for the notes.
