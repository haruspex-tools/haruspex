# What an upgrade can change

Until 1.0 haruspex is pre-release, and anything may change. This page says what its version numbers promise from 1.0: for the
code your application compiles against, and for the IR file, `haruspex.ir.json`, that `check --baseline` reads.

## Two kinds of change

The Zod, JSON Schema and `mssql` module that haruspex writes change for two reasons:

- **The tool's own choices**: the names it exports, how the module is laid out, what an emitter writes for the same
  [claim](README.md#words-the-pages-use), its options, exit codes and diagnostics;
- **The claims**: what haruspex can prove about your database. They change when a rule is found wrong and corrected, or when a
  new rule proves more.

The version number covers the first. The second follows your database and the rules, and every release reports it.

| Version | What may change |
|---|---|
| Major (2.0) | Any of haruspex's own choices: a name or the module layout, what an emitter writes for the same claim, a removed option, exit code or diagnostic (after a warning first), or the IR in a way a minor version may not. |
| Minor (1.1) | The claims, in either direction. A correction may make a claim weaker because the old one was false: a field becomes nullable. A new rule may prove more: a field becomes never null, or a value set appears. A correction is never held back for a major version. |
| Patch (1.0.1) | Nothing that haruspex generates, for any database, but the build the IR file names as the one that wrote it. |

So a minor version can change your types. A field that becomes nullable may fail to compile wherever your code assumed it never
was, and that is the point: the old type claimed something your database doesn't guarantee.

## How you find out

- **The release notes** have a "Type changes" section: each rule that changed, which way, why, and an invented example.
- **`haruspex check --baseline`**, given the IR from your last `generate`, reports for your own database every field that changes
  and whether the running application still fits ([checking against a baseline](command-line.md#checking-against-a-baseline)).
  Run it before you take the new types.

## The IR file

The IR has its own version, written first in every file as `irVersion`. It moves when the format does, not when a rule is
corrected: a document names the build that wrote it, which says whose rules made its claims.

- **At 1.0 every document is written as `1.0`**, and haruspex 1.0 still reads an IR written by a 0.x release from 0.46 on. So an
  IR you keep as a baseline before 1.0 goes on working.
- **A minor version of the IR only adds**: an optional property, or a new value a document may lack. It ships in a minor
  version of haruspex. A document that holds
  nothing new keeps the older label, so an older haruspex still reads it. Removing or renaming anything, or changing what
  something means, is a major version.
- **An older haruspex refuses a newer label**, and says so, rather than read past what it doesn't know: a new value can weaken a
  claim, and skipping it would claim more than the file does. Write the file again with the version of haruspex that will read it.
- **Each version's JSON Schema stays at its address** ([`schemas/ir`](../schemas/ir/README.md)), and a released one changes only
  to refuse what every released haruspex of that version refuses already.

The rules and the reasons behind them are in decisions [0168](decisions/0168-from-1-0-a-minor-version-of-the-ir-only-adds.md)
and [0169](decisions/0169-a-major-version-is-for-haruspex-s-own-choices-and-a-minor-one-for-the-claims.md).
