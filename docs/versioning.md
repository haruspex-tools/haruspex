# What an upgrade can change

Until 1.0 haruspex is pre-release, and anything may change. This page says what its version numbers promise from 1.0: for the
code your application compiles against, and for the IR file, `haruspex.ir.json`, that `check --baseline` reads. How to move a project
to a new version, step by step, is in [the upgrade guide](upgrading.md).

## Two kinds of change

The modules and the JSON Schema that haruspex writes change for two reasons:

- **The tool's own choices**: the names it exports, how the module is laid out, what an emitter writes for the same
  [claim](README.md#words-the-pages-use), its options, exit codes and diagnostics;
- **The claims**: what haruspex can prove about your database. They change when a rule is found wrong and corrected, or when a
  new rule proves more.

The version number covers the first. The second follows your database and the rules, and every release reports it.

| Version | What may change |
|---|---|
| Major (2.0) | Any of haruspex's own choices: a name or the module layout, what an emitter writes for the same claim, a removed option, exit code or diagnostic (after a warning), or the IR in a way a minor version may not. |
| Minor (1.1) | The claims, in either direction. A correction may make a claim weaker because the old one was false: a field becomes nullable. A new rule may prove more: a field becomes never null, or a value set appears. A correction is never held back for a major version. |
| Patch (1.0.1) | Nothing that haruspex generates, for any database, but the build the IR file names as the one that wrote it. |

So a minor version can change your types. A field that becomes nullable may fail to compile wherever your code assumed it never
was, and that is the point: the old type claimed something your database doesn't guarantee.

## How you find out

- **The release notes** have a "Type changes" section: each rule that changed, which way, why, and an invented example.
- **`haruspex check --baseline`**, given the IR from your last `generate`, reports for your own database every field that changes
  and whether the running application still fits ([checking against a baseline](command-line.md#checking-against-a-baseline)).
  Run it before you take the new types.

## What can go, and how you're warned

From the first release, a name you write or a tool reads is removed only after a release has warned of it, and only at the next
major version (before 1.0, the next minor one). A renamed name keeps working, exactly as the new one does, and every run that
uses it warns, naming its replacement and the version that removes it. A name no release has carried may still change.

| What | When it is renamed | Warned by |
|---|---|---|
| A key or a value of the config file | The old one is still read, and the schema takes it, marked `deprecated`: an editor strikes an old key through, and may not strike a value. Both names in one object are an error. | [HAR3026](diagnostics/HAR3026.md) |
| A command, an option or one of its aliases | The old one is still accepted, and `--help` shows only the new one. Both names at once are an error. | [HAR6047](diagnostics/HAR6047.md) |
| An environment variable haruspex reads | The old one is still read, unless the new one is set too, which is then read instead. | [HAR6047](diagnostics/HAR6047.md) |
| An exit code | Never: its meaning never changes. | |
| A diagnostic code | Never: one no longer reported is retired, keeping its page and its number ([decision 0036](decisions/0036-diagnostics-have-stable-codes.md)). | |
| The JSON report, `explain --json`, `graph --json`, `haruspex.files.json`, SARIF | Each has its own schema and version: a property may be added, and anything else needs a new version. | |
| The IR, and the names haruspex generates | As the rest of this page says. | |

The warnings never change a run's exit code. Each code's page lists the names it warns of. The rule and why are
[decision 0171](decisions/0171-a-name-is-deprecated-before-it-is-removed.md).

## The IR file

The IR has its own version, written first in every file as `irVersion`. It moves when the format does, not when a rule is
corrected: a document names the build that wrote it, which says whose rules made its claims.

- **At 1.0 every document is written as `1.0`**, and haruspex 1.0 still reads an IR written by a 0.x release from 0.46 on. So an
  IR you keep as a baseline before 1.0 goes on working.
- **A minor version of the IR only adds**: an optional property, or a new value a document may lack. It ships in a minor version
  of haruspex. A document that holds nothing new keeps the older label, so an older haruspex still reads it. Removing or
  renaming anything, or changing what something means, is a major version.
- **An older haruspex refuses a newer label**, and says so, rather than read past what it doesn't know: a new value can weaken a
  claim, and skipping it would claim more than the file does. Write the file again with the version of haruspex that will read it.
- **Each version's JSON Schema stays at its address** ([`schemas/ir`](../schemas/ir/README.md)), and a released one changes only
  to refuse what every released haruspex that reads that version refuses already.

The rules and the reasons behind them are in decisions [0168](decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)
and [0169](decisions/0169-a-major-version-is-for-haruspex-s-own-choices-and-a-minor-one-for-the-claims.md).
