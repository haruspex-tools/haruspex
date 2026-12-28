# A name is deprecated before it is removed

**Date:** 4 Dec 2026

**Decision.** Once a release has carried a name a user writes or a tool reads, haruspex removes it only after a release has
warned of it, and only at the next major version.

- **What it covers:** the config file's keys and values; commands, options (each alias too) and arguments; environment
  variables; exit codes; diagnostic codes. The machine formats with a schema of their own (the JSON report, `explain --json`,
  `haruspex.files.json`, SARIF) keep their own version rule, a property added within a version and anything else only with a
  new one, and are listed so that one page names everything. The IR and the generated names are decisions
  [0168](0168-from-1-0-a-minor-version-of-the-ir-only-adds.md) and
  [0169](0169-a-major-version-is-for-haruspex-s-own-choices-and-a-minor-one-for-the-claims.md).
- **A deprecated name keeps working exactly as before, and warns**, naming the old name, its replacement and the version that
  removes it. A name never changes meaning: a new meaning gets a new name, and the old one is deprecated. The config file's
  schema marks a deprecated key `deprecated: true`, and takes a deprecated value as a branch of an `anyOf` marked the same way,
  so both still validate in an editor or in CI, though an editor may strike through only the key; `--help` doesn't show a deprecated command or option,
  which is still accepted. Both names at once are an error for a key ([HAR3003](../diagnostics/HAR3003.md)) or an option
  ([HAR6019](../diagnostics/HAR6019.md)); for an environment variable the new one is read and the warning says the old one is
  ignored, since a CI service may set a variable the person can't unset.
- **Exit codes and diagnostic codes are never deprecated.** An exit code's meaning never changes, and a diagnostic code follows
  [decision 0036](0036-diagnostics-have-stable-codes.md): retired, never reused.
- **One code per kind of name:** [HAR3026](../diagnostics/HAR3026.md) for a key or a value of the config file, and
  [HAR6047](../diagnostics/HAR6047.md) for a command, an option or an environment variable. Each is a warning that never fails a
  run or changes its exit code, whatever the config file says, and neither can be acknowledged. Each page lists the names its
  code warns of, checked against the table.
- **When a name goes:** at the next major version after the release that first carried its warning, so that at least one
  release warns first. Before 1.0, at the next minor version: [decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)
  lets a 0.x release change anything, but early users run 0.x, and the warning costs little once the mechanism exists. A name no
  release has carried still changes freely. The removal version is computed from the version that first warned, never written
  by hand, and the warning promises it ("haruspex 0.2.0 removes it"), so a test fails once that version is the upcoming one and
  the name is still there.
- **How it is held:**
  - one table of deprecations in code, `Deprecations.Shipped`, from which the warnings come and against which the schema's
    marks, `--help` and the two pages are checked;
  - a committed snapshot of the public surface (`PublicSurfaceTests`), so any rename or removal shows in a diff;
  - the version the next release will carry, `<HaruspexUpcomingVersion>` in `Directory.Build.props`, which a release build is held
    to, as the "now" the table is measured against, since a preview build's own version is `0.0.0-preview`;
  - the surface of the last release, frozen by the first commit after it and required from then on, so that a name it had may
    leave the surface only as a deprecated name, and a deprecated name only at its removal version; and a name it had that
    stays keeps its meaning (what an alias stands for, what an exit code says, what an argument takes).

**Context.** The promise of 1.0 includes a stable config schema and a stable command line, "with deprecation warnings before
anything is removed". Diagnostic codes already had a rule (0036), and the IR and the generated names had 0168 and 0169; nothing
marked a key or an option as deprecated. No release had been made, so nothing yet needed it. The maintainer decided the six questions
on 4 Dec 2026, taking every recommendation.

**How it works.** An old key or value is renamed in the parsed config file before the reader checks it, so the reader sees only
the new name and the run gives exactly what the new name gives; a problem in what the key holds still names the key as written,
at its line. An old command or option is an alias of the new one while the command line is parsed, so the parser reads its value
as it reads the new one's, and is taken off before `--help` reads the tree. An old variable's value is read under the new name.
The warnings about the command line are the whole run's, not a module's, so the JSON report holds them in `warnings`, a property
version 1 of its schema adds, written only when there is one. The mechanism is proved on deprecations of invented names that
only the tests hold, and a test fails if the shipped table ever shares a name with them.

**Alternatives.**
- *One code per deprecation*, in the layer's range. Every rename would spend a code, and a team filtering warnings would need to
  know each one; one code per kind finds them all.
- *A fixed time*, such as six months, rather than the next major version. A calendar drifts from releases, and a major version is
  when users expect removals.
- *The schema's `deprecated` mark generated from the table.* The config file's schema is written by hand, so a test holds it to
  the table instead, in both directions.
- *An error when an environment variable is set under both names*, as for a key or an option. A CI service may set the new one
  for every job, and the person running haruspex can't always unset the old.

**Reason.** A user upgrading haruspex should meet a removal only after a release has told them, in the run itself, what to write
instead and when the old name goes. Holding the rule by a table, a snapshot and tests, rather than by care, makes a rename without
the table fail in review, and a removal forgotten fail on the release that promised it.

**See also:** [what can go, and how you're warned](../versioning.md#what-can-go-and-how-youre-warned), for a user;
`src/Haruspex.Config/Deprecations.cs`, the table; CONTRIBUTING.md, for a contributor's part.
