# The npm packages

The haruspex command is a .NET program, compiled ahead of time to one native binary per platform (Native AOT, in CI's native job). Its
users are mostly TypeScript teams, who already have Node and npm, so its main way in is npm: `npm install haruspex`, then
`npx haruspex generate` or a package script, with no .NET runtime and nothing to compile. This folder builds those packages.
Until the first release is published, CI and the script below make tarballs, which install from the file
([the README's Install section](../../README.md#install)); a release is published to npm by [the release workflow](#a-release).

## The layout

One small package, `haruspex`, holds the command, and one package per platform holds that platform's binary:

| Package | Holds | Installed |
|---|---|---|
| `haruspex` | `bin/haruspex.js` (the command), `lib/launcher.js`, the JSON Schema of `haruspex.json`, the licence | always |
| `@haruspex.tools/linux-x64`, `@haruspex.tools/linux-arm64` | `haruspex`, linked against glibc, and its [licences](#licences) | on Linux with glibc, on that CPU |
| `@haruspex.tools/darwin-arm64`, `@haruspex.tools/darwin-x64` | `haruspex` and its licences | on macOS, on that CPU |
| `@haruspex.tools/win32-x64` | `haruspex.exe` and its licences | on Windows on x64 |

`haruspex` lists every platform package in `optionalDependencies`, at its own version exactly. Each platform package sets
`os`, `cpu` and, on Linux, `libc`, so npm installs the one that matches the machine and skips the others; an optional
dependency that doesn't match is not an error. The command (`bin/haruspex.js`) is a few lines of JavaScript: the launcher
works out which platform package belongs to this machine, finds its binary with Node's own module resolution, checks that it
is the same version as itself, and runs it with the arguments as given, its standard streams inherited and its exit code
passed back. `lib/launcher.js` holds the table of platforms, which the pack script reads too, so there is one list.

The Linux binaries need glibc 2.34 or later (the newest symbol version they use): Ubuntu 22.04, Debian 12 and RHEL 9 have it,
and an older distribution fails when the binary starts. The Linux x64 binary's note of the x86-64 levels it needs (`readelf
-n`, which the loader checks before the program starts) names only x86-64-baseline. CI's native job checks both for each
Linux binary before it keeps it (`floors.mjs`, which holds the floors), so a build that needs more fails there.

Both come from the image the binary is built on as much as from the code. Its glibc bounds the newest symbol version the
binary can be linked against, and Ubuntu 26.04's runner installs the x86-64-v3 variant of glibc's startup files, whose note
makes every binary linked with them need x86-64-v3, refused with exit code 127 ("CPU ISA level is lower than required") on a
processor without AVX2. CI built the x64 binary there in November 2026, so those binaries carry that note; it is now built on Ubuntu
24.04, named rather than `ubuntu-latest`, whose startup files say x86-64-baseline. Apart from the note, the .NET runtime checks
at start that the processor has the instruction sets the AOT compiler targeted (its default, as no instruction set is set),
and stops with "The required instruction sets are not supported by the current CPU" if not; which set that is hasn't been
measured, on Linux, Windows or macOS. There is no binary for musl (Alpine) or for Windows on arm64 yet; on those the launcher
says so and lists the platforms there are.

### What it borrows

The layout is esbuild's and Biome's, which solved this first:

- **From both:** a main package whose optional dependencies are the platform packages, each limited by `os` and `cpu`, at
  the main package's exact version, and named by npm's own names for the platform (`process.platform`, `process.arch`).
- **From esbuild:** the scope with a package per platform named `@scope/<os>-<cpu>`, and `preferUnplugged` on each, so Yarn's
  Plug'n'Play leaves the binary on disk where it can run; the check that the binary's package is the launcher's version; and
  an error that says why a platform package can be missing (optional dependencies left out, or `node_modules` copied from
  another platform).
- **From Biome:** no install script. The command is a JavaScript launcher that runs the binary on each call, so installing
  runs nothing, which `--ignore-scripts` and pnpm's default would otherwise skip. Its exit code for a binary killed by a signal
  is 128 plus the signal's number, as a shell's is. And the config file's JSON Schema is in the main package, so `$schema`
  resolves in `node_modules`.
- **Not borrowed:** esbuild's install script that copies the binary over the launcher to save starting Node, its WebAssembly
  fallback, and both tools' variable that names a binary to run instead. A build runs haruspex once, so starting Node costs
  little, and a binary from elsewhere can be run directly.
- **Different:** `libc: ["glibc"]` on the Linux packages, where Biome's are split by glibc and musl and esbuild's binaries are
  static. The haruspex binaries are linked against glibc, so npm 10.4 and later skip them under musl, and the launcher reads the C
  library from `process.report` as well, for an older npm that doesn't.

## The IR package

`ir/` is another package, `@haruspex.tools/ir`, with which a backend written outside haruspex reads the IR
([writing a backend](../../docs/writing-a-backend.md),
[decision 0206](../../docs/decisions/0206-a-backend-in-any-language-reads-the-ir-through-a-package.md)):

| Package | Holds | Installed |
|---|---|---|
| `@haruspex.tools/ir` | the reader, its types and its helpers, the conformance kit with its cases, the licence and [those of the samples](#licences) | by a backend's author |

It holds no binary, so `pack-ir.mjs` packs it from a clone alone, at the version the `haruspex` package of the same commit has. No
workflow runs that script, and `publish.mjs` refuses the package, until the maintainer settles its name and publishes it.

The conformance kit's cases, `lib/cases.mjs`, are written as the package is staged (`conformanceCases` in `packages.mjs`), from the IR
and the rows in `tests/fixtures`, and aren't committed
([decision 0212](../../docs/decisions/0212-a-backend-is-held-to-recorded-rows.md)). So a clone's `ir/conformance.mjs` runs only once
it is packed or staged.

`generate-ir.mjs` writes `ir/types.d.mts` and `ir/lib/schema.mjs` from the newest schema in `schemas/ir`. Run it after a change to
the IR's schema, and read what changed in the types: a test fails while either file isn't what it writes. A rule the schema can't
say goes in `ir/lib/rules.mjs` by hand, as it does in haruspex's own reader; `IrPackageReaderTests` fails until the two agree.

## The version

A preview's packages share one version, `0.0.0-preview-<commit>`, the first eight hex digits of the commit the binaries were
built from: `0.0.0-preview-250ced9c`. The binary carries the same version: the build makes its informational version
`0.0.0-preview-<commit>+<the whole commit>` (`Directory.Build.props`), which `--version` prints, so a user who quotes it quotes
the package's version, with the commit after the `+`. The pack script looks for exactly that string in each binary and refuses
one built from another commit or stamped with another version, so a tarball can't say it holds what it doesn't. Built outside
a git checkout, the binary's version is `0.0.0-preview`. 0.0.0 sorts below any release. A release's packages carry the release's version (`0.1.0`), and its
binary says `0.1.0+<the whole commit>`; the pack script is given that version (`--release 0.1.0`) and checks every binary says
it, so a preview's binary is never packed as a release's, nor a release's as a preview's.

## A release

A release is made by one workflow, [`release.yml`](../../.github/workflows/release.yml), when a tag `v<its version>` (`v0.1.0`)
is pushed on a commit on `main`; [decision 0177](../../docs/decisions/0177-a-release-is-built-and-published-by-one-workflow-from-a-tag.md)
says why it works as it does. It builds each binary with two build properties:

```sh
dotnet publish src/Haruspex.Cli -c Release -r <rid> -p:HaruspexNativeAot=true -p:HaruspexRelease=true -p:VersionPrefix=0.1.0
```

`-p:HaruspexRelease=true` drops the preview's suffix, so the version is `0.1.0` and, with the SDK's commit, the binary says
`0.1.0+<the whole commit>`; and it marks the binary a release, in the assembly's metadata, so that it names the
schemas of the config file and of the JSON report at the tag's address, `https://haruspex.tools/schemas/v0.1.0/...`, rather than `main`'s
([the configuration](../../docs/configuration.md)). The build refuses a release without its own version, and one whose version
isn't `<HaruspexUpcomingVersion>` in [`Directory.Build.props`](../../Directory.Build.props), the version the table of deprecations
is measured against ([decision 0171](../../docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md)). Every IR file a release
writes names that version and commit as its writer (`source.writtenBy`). Pushing the tag also publishes the tag's schemas at
that address (the site is built from `main` and every tag; [site/README.md](../../site/README.md)). The config file's schema in
the release's `haruspex` package has that address as its `$id`, as the site's copy does, and a preview's has `main`'s: the
repository's file names `main`, and the pack script writes the release's address in its place with the site's own function
([`schema-id.mjs`](../../site/schema-id.mjs)), changing no other byte and refusing any other `$id`. The IR's schemas name their
version in their file names (`schemas/ir/<version>.schema.json`), on `main`, and need no tag.

### What the maintainer does

In this order, for the first release; for a later one, from step 4:

1. **Publish a placeholder of each platform package by hand.** npm sets a trusted publisher only on a package it already has,
   so each of `@haruspex.tools/linux-x64`, `linux-arm64`, `darwin-arm64`, `darwin-x64` and `win32-x64` is published once as
   version `0.0.0`, as `haruspex` was. 0.0.0 sorts below every release, so once a release is published npm's `latest` moves
   to it, and no range a user writes for a release (`^0.1.0`) matches the placeholder. In an empty folder, signed in to npm
   with two-factor authentication, for each package:

   ```sh
   npm init -y --scope=@haruspex.tools > /dev/null
   npm pkg set name=@haruspex.tools/linux-x64 version=0.0.0 license=Apache-2.0 \
     description="Reserved for the haruspex binary for Linux on x64; install haruspex instead." \
     repository.type=git repository.url=git+https://github.com/haruspex-tools/haruspex.git
   npm publish --access public
   ```

   The placeholder holds no binary, and `haruspex` 0.0.0 doesn't depend on it, so nothing installs it.
2. **Make the environment `release`** in the repository's settings (Environments), with the maintainer as its required
   reviewer and deployment limited to tags matching `v*`. The npm job runs in it, and npm's policy names it, so a workflow
   edited on a branch can't publish to npm. The npm job is the first that publishes, and the attestations and the GitHub
   Release follow it, so a release run asks for one approval, before anything is published, and a run declined leaves
   nothing behind. The environment holds npm alone: anyone who may push a tag `v*` could push one on a commit whose
   workflow was edited to leave the guard out, and have it attest and create a Release, as only a ruleset on tags would stop.
3. **Set npm's trusted publisher on each of the six packages**, no more than two days before the tag is pushed: a new policy
   that publishes nothing within two days expires. In each package's settings on npmjs.com (Trusted publishing, GitHub
   Actions), or with `npm trust github <package> --repository haruspex-tools/haruspex --file release.yml --environment release
   --allow-publish`: the organisation or user `haruspex-tools`, the repository `haruspex`, the workflow `release.yml`, the
   environment `release`, and "npm publish" allowed.
4. **Write the release's notes**, `docs/releases/<version>.md` ([`docs/releases`](../../docs/releases/README.md)), on `main`,
   and check that `<HaruspexUpcomingVersion>` is that version.
5. **See that CI passed on the commit** to be tagged: `gh run list --workflow CI --commit <commit>`. The release builds and
   checks each binary, but runs neither the unit tests nor the differential ones, so the guard refuses a tag on a commit CI hasn't
   passed on. A pull request's run doesn't count, since it tests a merge. A run also ends as failed or cancelled when GitHub had no
   machine for one of its jobs, most often a macOS one: the job is cancelled before it starts, and its page says it "was not acquired by
   Runner". Run such jobs again before tagging, and wait until the run passes: `gh run rerun <run id> --failed`, which takes the
   cancelled jobs too and leaves those that passed.
6. **Make a dry run of that commit**: `gh workflow run Release --ref main` while it is `main`'s latest, and wait until it passes. Run
   by hand, the workflow is always a dry run. It builds, packs, installs and assembles everything the release will, so what fails
   there costs no version. It never reaches the three jobs that publish, which are first tried by a release. A change to the workflow
   is tried the same way, from a branch that holds it (`--ref <branch>`).
7. **See that the site may deploy from a tag**: the environment `github-pages` allows tags `v*` as well as `main`
   ([site/README.md](../../site/README.md#setting-it-up)). Without that rule the tag's schemas aren't published, and every config file
   the release's binary writes names an address that answers 404.
8. **Push the tag** on the commit on `main`: `git tag v0.1.0 <commit>`, then `git push origin v0.1.0`.
9. **See that the tag's schemas are served**, once the Site run the tag started has finished: this prints 200.

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' https://haruspex.tools/schemas/v0.1.0/haruspex.schema.json
   ```

   If it doesn't, mend the site before the next step ([site/README.md](../../site/README.md)): nothing has been published to npm yet.
10. **Approve the npm job** when it waits for the environment's reviewer: the run's one approval.

### What runs

Each job waits for the one before it, and a job that fails stops the rest:

1. **Check the tag** ([`packaging/release/guard.mjs`](../release/guard.mjs)): `v` and a plain `major.minor.patch`, that version
   is `<HaruspexUpcomingVersion>`, the commit is on `main`, CI passed on that commit, and the notes are there with their
   "Type changes" section.
2. **Build**: CI's own native, pack and install jobs ([`build.yml`](../../.github/workflows/build.yml)) with the release's
   version. Each binary must print `<version>+<commit>` and pass the example's check, its licences and its floors; the pack
   script refuses one that doesn't say the version; the tarballs are installed on each platform.
3. **Assemble**: an archive per platform (`haruspex-<version>-<rid>.tar.gz`, `.zip` for Windows) holding the binary and its
   licences, the bill of materials (`haruspex-<version>.spdx.json`, [`sbom.mjs`](../release/sbom.mjs)), the SHA-256 of each
   (`haruspex-<version>-checksums.txt`) and the Release's text ([`notes.mjs`](../release/notes.mjs)). Then npm reports what it
   would publish.
4. **Publish to npm** ([`publish.mjs`](publish.mjs)), once the maintainer approves: each platform package, then
   `haruspex`, with provenance.
5. **Attest** every binary, archive and npm tarball, and the bill of materials against the binaries and archives.
6. **Create the GitHub Release**, as a draft with every file, then published. A draft an earlier run left is given its
   title, text and files again, and refused if it holds a file the run didn't make.

A run that fails part way is finished from its own page with "Re-run failed jobs": a published Release is left as it is, and
a package already published from the same tarball is skipped. A version npm already holds from another tarball can't be
published again; that release needs a new version.

**When npm has the release and the GitHub Release can't be made.** npm is published first, so a run that fails in the attestations or
in the GitHub Release leaves packages on npm that can't be taken back. Run the failed jobs again first. If they can't pass, because the
workflow itself is at fault, the Release is made by hand: the run keeps its files as the artifact `release-assets` for 7 days, and
nothing else holds the same bytes afterwards, so download them at once.

```sh
gh run download <run id> --name release-assets --dir release
```

The failed job may have left a draft, with some of the files or none. Look for one, and delete it before making another. A published
Release (`isDraft` is `false`) is left alone: the job had finished it.

```sh
gh release view v0.1.0 --json isDraft,assets
```

```sh
gh release delete v0.1.0 --yes
```

```sh
gh release create v0.1.0 --draft --verify-tag --title "haruspex 0.1.0" --notes-file release/release-body.md release/assets/*
```

Look the draft over, then publish it with `gh release edit v0.1.0 --draft=false --latest`. What can't be made by hand is an attestation,
which only the workflow can sign: say in the Release's text that its files have none, and take out the lines that tell a reader to check
one. npm's own provenance isn't affected. Mend the workflow on `main`, for the next version.

### After the release

The first commit on `main` after the tag does four things. The first two see that no name the release carried goes without a warning:

1. Moves `<HaruspexUpcomingVersion>` on, to the version the next release will carry (`0.2.0`, or `1.0.0`).
2. Copies `tests/Haruspex.Tests/Snapshots/PublicSurfaceTests.Surface.verified.txt`, the surface the release carried, to
   `released-surface.txt` in `tests/Haruspex.Tests/Surface/`, replacing the last release's. `PublicSurfaceTests` then fails if
   a name the release had leaves the surface except through the table of deprecations.
3. Adds the next release's row to [the upgrade guide](../../docs/upgrading.md#what-each-release-changes), which `UpgradeGuideTests` asks for
   as soon as `<HaruspexUpcomingVersion>` moves.
4. Takes "not yet released" off the release's row in [`docs/releases`](../../docs/releases/README.md), and adds the next one's.

## Making the tarballs

CI makes them on every run (the `npm-pack` job in [`build.yml`](../../.github/workflows/build.yml), which CI calls), from the binaries its native
jobs built; the `npm-install` jobs install them into an empty project on each platform and run `npx haruspex --version` and
`npx haruspex generate`. Only a run started by hand on `main` (`gh workflow run CI --ref main`) keeps them for 30 days as the
artifact `haruspex-npm`, and its binaries as `haruspex-<rid>`: those are the ones handed out. Every other run's artifacts
are kept a day, with `unreviewed-pr-` before the name for a pull request and `ci-` for any other run, so that nobody takes
a pull request's binaries for the project's. To make the tarballs locally, download the native artifacts of a successful
run started by hand on `main` into a folder (the `gh` CLI lays them out as the script expects, a folder per platform), then:

```sh
gh run download <run id> --pattern 'haruspex-*-*' --dir binaries      # the native artifacts, not haruspex-npm
node packaging/npm/pack.mjs --binaries binaries --out artifacts/npm --commit <the run's commit>
```

`--commit` defaults to the commit checked out. A release's tarballs are made the same way, from a release's binaries, with
`--release <its version>`. Without every platform's binary the script refuses, unless `--only` names the
platforms to pack, as npm names them (`--only darwin-arm64,win32-x64`). The main package lists every platform whichever are
packed. Run it on Linux or macOS: npm on Windows packs every file as not executable, so there the script packs only the
Windows binary. It needs Node and npm, and nothing else. `node --test 'packaging/npm/test/*.test.mjs'` runs its tests, which
`NpmPackagingTests` runs with the rest; they need Node 21 or later, the first whose `--test` expands a glob itself.

## Names and publishing

The names are [decision 0061](../../docs/decisions/0061-the-npm-packages-are-haruspex-and-a-scope-per-platform.md).

## Licences

A Native AOT binary contains the .NET runtime, with the third-party components its notices list, and haruspex's libraries
(ScriptDom and System.CommandLine, under the MIT licence), whose licences ask that their notices go with every copy. So each
platform package holds, beside its binary, haruspex's `LICENSE` and a `licenses` folder with the runtime's, the AOT compiler's
and the two libraries' licences and notices. The publish puts them beside the binary, the native artifact carries them, and
the pack script refuses a binary whose artifact lacks any of them. [packaging/licenses](../licenses/README.md) says what each
is and where it came from.

The IR package's cases include recorded results from two fixtures cut from Microsoft's sample databases, under the MIT licence. Its
`licenses` folder holds each one's notice, copied from the fixture's `license.txt` when the package is laid out.
