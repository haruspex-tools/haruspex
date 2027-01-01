# The command line

The command `haruspex` has five subcommands. `init` writes a starter config file, `generate` writes the module and says
what changed since the last run, `check` fails in CI when the module in the output folder (in CI, the committed one) would change,
`explain` says why a field is what it is, and `graph` says what each object of the database uses. The command is run many
times a day, so by default it says what it did and what needs attention, and counts the rest. Everything else is a flag away.
This page says what each prints, the options, the machine formats, the environment variables it reads and its exit codes. The
essentials come first, from [what a run prints](#what-a-run-prints) to [colour](#colour-links-and-progress); the
[advanced features](#advanced-features) follow: the formats for tools and CI, `explain`, `graph`, and a baseline.

No package is published yet, so a build from source puts no `haruspex` on the `PATH`. Run it from your project's folder
through the clone you built ([Install](../README.md#install)), as `dotnet run --project <clone>/src/Haruspex.Cli -- init`, and
the same with `generate` or `check`; or, where there is [a preview](../README.md#a-preview-from-npm-tarballs) and you have installed it, as
`npx haruspex init`. For CI,
[the CLI's README](../src/Haruspex.Cli/README.md) has a GitHub Actions job to copy: it runs `check --all`, which checks one
module as it checks several. How
a run works inside is [the CLI's README](../src/Haruspex.Cli/README.md); why the output is designed so is
[decision 0064](decisions/0064-the-command-line-s-output-is-designed.md).

```sh
haruspex init                                           # find the database below here, write haruspex.json
haruspex generate                                       # write the module, and say what changed
haruspex generate db --include 'sales.*' --out src/db   # without a config file
haruspex check --all                                    # in CI: fail if a module in its output folder would change
haruspex generate --baseline release/Shop.dacpac        # types that work before and after the change is deployed
haruspex check --baseline release/Shop.dacpac           # and fail if the application already running would break
haruspex explain shop.order_summary last_shipped        # why a field is what it is, from the committed IR
haruspex graph db --json                                # what each object uses, for a script to read
```

## What a run prints

A run that succeeds prints its summary to standard output first: what it typed, what it wrote, and what changed since the
last run. Errors and warnings follow in full on standard error, each as a compiler writes one
(`file:line:column: severity code: message`), so editors and terminals go to it. Notes, one for each unknown, are counted by
reason, not listed. Paths below the working directory are shown from it.

**What is counted as an unknown** is each place in the output whose claim rests on something haruspex can't type: a column
whose type is unknown, and a column whose type is known that may be null because of an unknown assigned to the
variable it reads, as `SELECT @total = MAX(t.missing) FROM sales.orders AS t` does, or written to a column whose type is fixed
already or that holds what its writes stored, as an `UPDATE` of a temporary table does. Each is a note and an entry in the IR's
`unknowns`, so the summary, its counts by reason, the JSON report's `unknowns` and `"check": { "unknowns": "fail" }` all count
the same ones. An unknown that changes no claim, as a column that can't be found in a `WHERE`, isn't counted
([decision 0223](decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)); such a column is a warning
instead, [HAR2110](diagnostics/HAR2110.md), since SQL Server refuses it.

**A first run** has nothing to compare with, so it says so and counts the unknowns by reason. Each reason's code has a page
in [the diagnostics](diagnostics/README.md):

```text
haruspex: 4 procedures, 3 unknowns. Wrote src/db/haruspex.ir.json and src/db/haruspex.zod.ts.
First output in src/db, so nothing to compare with.
Unknowns by reason (--verbose lists each):
  1  HAR2009  A column that can't be found or is ambiguous
  1  HAR2013  JSON whose shape isn't visible
  1  results only a declaration can give, as the warnings say
What each code means: https://haruspex.tools/diagnostics/
haruspex.json: warning HAR4204: kennel.find_dogs: its result sets are unknown: EXEC sp_executesql @sql runs dynamic SQL, …
```

Output split into modules ([`split`](configuration.md#splitting-the-output-into-modules-split)) is a file per emitter per
module, so the first line counts them and names the modules instead:

```text
haruspex: 6 procedures, 2 query files, no unknowns. Wrote 15 files to src/db: the IR and the modules admin, queries, sales and shop, with what they share.
```

The first line doesn't count the list of the files written, `haruspex.files.json`, which `generate` keeps beside them. A run that
no longer writes a file the last one did, for a module taken out of the split or an emitter taken off `emit`, removes it, as the
list names it, and says so on the next line
([the files generate removes](configuration.md#the-files-generate-removes)):

```text
Removed src/db/admin.jsonschema.json, src/db/admin.mssql.ts and src/db/admin.zod.ts, which this run no longer writes.
```

**A run that changes nothing**, which is most runs, is one line:

```text
haruspex: nothing changed since the last run: 4 procedures, 3 unknowns (--verbose lists them).
```

**A run after a change to the database** reads the IR it is about to write over and says what changed, as `check` would:
each change of claim, marked `+` for what a reader now receives, `-` for what it no longer does and `~` for the rest; then
the unknowns that are new or gone (known now, or of a field or an object that is no longer there), matched by their object, path and reason, so a procedure moved down its file keeps its
unknowns:

```text
haruspex: 4 procedures, 3 unknowns. Wrote src/db/haruspex.ir.json and src/db/haruspex.zod.ts.
7 changes since the last run:
  - kennel.count_dogs: removed
  - kennel.get_dog results[0][].nickname: removed (unknown (unresolved-column), nullable)
  + kennel.get_dog results[0][].notes: added (string, nvarchar(max), nullable)
  ~ kennel.get_dog results[0][].name: became nullable
  ~ kennel.list_dogs results[0][].name: became nullable
  ~ kennel.list_dogs results[0][].name: presence changed from always to omitted-when-null
  + kennel.walk_dogs: added
Unknowns: 1 new, 1 gone, 2 as before (--verbose lists them).
  + kennel.walk_dogs results[0][].walker: HAR2008 A table the project doesn't define (db/procedures.sql:12:8)
  - kennel.get_dog results[0][].nickname: HAR2009 A column that can't be found or is ambiguous
What each code means: https://haruspex.tools/diagnostics/
```

When no claim changed but an emitted file's text did (a comment written from a reason, or the output of another version), it
names the file, and one that wasn't in the folder is said to have been written. An earlier IR of another version, or one that doesn't read, can't be compared: the run says why and gives the
first run's summary.

**A run that fails** writes nothing, gives each error in full, and closes with a line saying so. Warnings that results can only be
declared are counted, not given, unless you ask with `--verbose`:

```text
db/broken.sql:1:42: error HAR1001: Incorrect syntax near 'FROM'.
haruspex: 1 error; nothing was written.
```

**What `check` will fail on.** A selected procedure whose results are unknown and not declared fails `check`
([HAR6016](diagnostics/HAR6016.md)) however often the module is written, so `generate` says so under its summary:

```text
haruspex check fails on 2 procedures, whose results are unknown: kennel.find_dogs and kennel.run_report.
```

Past five it gives the count, and `--verbose` names them. A run that changes nothing says only this of them, not each warning again
([HAR4204](diagnostics/HAR4204.md)); `--verbose` says why each is unknown. With `"check": { "unknowns": "fail" }` in the config file it says that
`check` fails on each unknown.

**`check`** says the same, but writes nothing and compares with the files in the output folder: in CI, the ones committed. When it passes it is one line:
`haruspex: 3 procedures, 2 unknowns (--verbose lists them). src/db is up to date.` When it fails, each change is an error at
its procedure (HAR6014), or, for a value that became nullable, at its new reason's place (the column declared nullable, the
outer join), and the closing line says what to do. It also fails on a selected procedure or query file whose results are unknown,
which is an error of its own (HAR6016), and a second closing line says that committing the module doesn't change that. A check that fails on unknowns
(`"check": { "unknowns": "fail" }`) lists them without being asked.

**`--verbose`** adds every note to the default, each unknown grouped under the procedure or query file it is in:

```text
kennel.get_dog (1 unknown)
db/procedures.sql:5:26: note HAR2009: kennel.get_dog results[0][].nickname: The table kennel.dog has no column nickname.
```

**`--quiet`** prints errors only, and nothing at all when the run succeeds.

**Warnings acknowledged.** A warning the config file's `acknowledge` names, by its code and subject, is counted rather than
said (`2 warnings acknowledged (--verbose lists them).`); `--verbose` lists each with why
([the configuration](configuration.md#warnings-acknowledged-acknowledge)).

**Said once.** Where the results of several procedures are unknown because of one statement, since they call the procedure it is in,
the text and the annotations in GitHub say one warning, or in `check` one error, with that statement and the procedures it reaches:

```text
haruspex.json: warning HAR4204: the result sets of 3 procedures are unknown: EXEC sp_executesql @sql runs dynamic SQL, a string built when the procedure runs, so its result sets are not known. (procedures.sql:2:1) It is in kennel.run_report, which kennel.daily and kennel.weekly reach through a call. Declare procedures["kennel.run_report"].results in haruspex.json, as "none" or a JSON Schema.
```

`--verbose`, `--format json` and `--format sarif` give one for each procedure.

## Options

`generate` and `check` take the same options, and `check` one more:

| Argument or option | What it is |
|---|---|
| `source` | The folder of `.sql` files, the `.sqlproj` or the `.dacpac` to read; or several folders of `.sql` files, read as one database (`haruspex generate tables procedures`), none of them a `.sqlproj` or a `.dacpac` ([HAR6044](diagnostics/HAR6044.md)). Replaces `source` in the config file ([several folders](configuration.md#several-folders-source-as-a-list)). |
| `--config`, `-c` | The config file. By default, `haruspex.json` in the working directory or the nearest folder above it. Give it again for more modules. |
| `--all`, `-a` | Every `haruspex.json` below the folder given, or below the working directory, each a module. |
| `--include`, `-i` | Procedures to type, as `schema.name`, where `*` and `?` match within a part; give it again for more. Replaces the config file's includes for this run, which then removes no file of the last run's ([the files generate removes](configuration.md#the-files-generate-removes)). |
| `--out`, `-o` | The folder to write to, or for `check` to compare with. Replaces `out` in the config file. |
| `--baseline`, `-b` | The database before the change being made, a folder of `.sql` files, a `.sqlproj`, a `.dacpac` or an IR file: `generate` writes types that work against both ([below](#generating-against-a-baseline)), and `check` also fails on what the application already running would fail on ([below](#checking-against-a-baseline)). Replaces `baseline` in the config file. |
| `--fit-only` | `check` only, with a baseline: judge only whether the module fits it, without reading the output folder ([below](#checking-against-a-baseline)). |
| `--verbose`, `-v` | Also list every note. |
| `--quiet`, `-q` | Print errors only. |
| `--color` | `auto`, the default, `always` or `never` (below). |
| `--format` | `text`, the default; `json`, `sarif` or `github` (below). |

`init` takes one argument, the `.sqlproj`, `.dacpac` or folder of `.sql` files to read, when it shouldn't look for one.
`haruspex --help` and `haruspex <command> --help` list the same (`-h`, `-?`, `/h` and `/?` are other names for `--help`), and
`haruspex --version` prints the version.

## `init`

`haruspex init` finds the database's files below the working directory and writes a `haruspex.json` that reads them, types every
procedure of each schema that has one, and writes to `src/db`, or to `generated` when there is no `src` folder. It never writes over a
config file. For a project whose scripts are in `database`, beside an `src` folder, it prints:

```text
haruspex: wrote haruspex.json, which reads database and types every procedure in audit and sales, written to src/db.
Next, run haruspex generate. Then narrow each schema's "include" to the procedures the application calls.
Keep src/db out of your formatter (in .prettierignore, or as "!src/db" after "**" in Biome's files.includes): haruspex check fails on a file a formatter restyled.
```

and writes:

```jsonc
// haruspex's settings, written by haruspex init. Each is described in
// https://haruspex.tools/docs/configuration
// where "The settings you probably want" says which most projects need next: the callers' session,
// a DACPAC's build, the collation of a folder of scripts.
{
  "$schema": "https://haruspex.tools/schemas/main/haruspex.schema.json",
  "source": "database",
  "out": "src/db",
  // What to write: the schemas and their types. Add "mssql" for a function that calls each procedure through the mssql package.
  "emit": ["zod"],
  // Which procedures to type, by schema: every one, to start. Narrow each "include" to those the application calls.
  "schemas": {
    "audit": { "include": ["*"] },
    "sales": { "include": ["*"] },
  },
  // The SET options the callers' connections run with, which decide what may be null. The line below is what the mssql
  // package's driver sets: uncomment it if every caller connects through that driver.
  // "session": { "ansiWarnings": true, "arithAbort": true, "concatNullYieldsNull": true, "numericRoundAbort": false },
}
```

### How init chooses the source

Init looks four folders deep, for one `.sqlproj` first, then one `.dacpac`, then a folder of `.sql` files. It looks for a DACPAC in `bin`
too, where a build writes one, leaving out the packages of SQL Server's system databases a build copies beside it. Hidden folders,
`node_modules`, and `bin` and `obj` for anything but a DACPAC, are passed over.

A folder source reads every `.sql` file below it ([the configuration](configuration.md#reading-a-folder-of-scripts-source)), so init
tells the database's scripts from the application's query files. A **query file** here is a script the folder reader passes over whole
(queries, `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `EXEC`, `SET NOCOUNT`), since it changes nothing about the database. Any other
may, so it is one of the **database's scripts**: a definition, an `ALTER`, a `DROP`, an `sp_rename`, a `NOCHECK`, a bulk load, a
`SELECT … INTO` a permanent table, or one that doesn't parse.

The source is the deepest folder that holds every one of the database's scripts, which keeps the application's own folder, with its
installed packages, out of it. Where query files are near them:

- **In a folder of their own, outside that one**, they aren't read as the database's scripts. Init names the folder, for you to add as
  [`queries`](configuration.md#query-files-queries) if that is what it holds.
- **In the folder that would be the source**, the source is instead [the list](configuration.md#several-folders-source-as-a-list) of
  the folders directly below it that hold the database's scripts (`"source": ["procedures", "tables"]`), which leaves the others out.
- **In that folder, with one of the database's scripts directly in it too**, which a list of folders can't name, init reads the folder,
  says it holds the query files, and names the folders and scripts of the database, for you to put together in one folder of their own.
- **In a folder inside one of the listed folders**, they are read as that folder's, and named with it.
- **In a folder that has the database's scripts only further down**, so that the folder can't be named, each is named as itself. It is
  either left out, with the `queries` entry that would type it, or read as the database's and not typed, with the database's scripts
  below its folder, which keep the folder in the source.

### What else init says

Two schemas can have procedures whose generated names are the same, since [a name leaves its schema
out](configuration.md#naming). Init then gives one of the two a `prefix`, its own name, and says so: the schema with the most procedures
keeps its names, or the first in ordinal order where they have as many. It names each pair no prefix settles, for you to
name in `procedures` first. A schema that scripts write in two cases is one block, in the spelling most of its procedures use.

When reading the source finds errors (a script that doesn't parse, a project file that isn't one), init says them, writes the file and
ends in 1. A script that doesn't parse can hide a schema, so
correct the errors, remove `haruspex.json` and run init again. A single `.sql` file isn't a source: init asks for its folder, and ends in 2.

The `session` line is written commented out, so nothing is assumed of the callers until you uncomment it: another caller, such
as an agent job, may set less than the driver ([the callers' session](configuration.md#the-callers-session-session)).

Where a config file is already there, init stops (HAR6021). When it finds nothing it says so
(HAR6022), and when it finds two project files, or two DACPACs and no project file, it names them and asks for one (HAR6023):
`haruspex init Sales/Sales.sqlproj`. [The configuration](configuration.md) describes every setting the file can have.

## Exit codes

Fixed, so scripts and CI can rely on them. A run over several modules exits with the highest of theirs.

| Code | Meaning |
|---|---|
| 0 | Success, with or without warnings and notes; `init` wrote its file |
| 1 | The input has errors (SQL that doesn't parse, SQL or a chain of objects that is [too deep to read](diagnostics/HAR1028.md), an object defined twice, a file that isn't a DACPAC, a parameter, a column or a key whose name the generated code can't hold), the output couldn't be written, or a check failed (a baseline's included); or `init` wrote its file, but reading the source found errors |
| 2 | The command line or the config file is wrong, or a file or URL the config file names, such as a schema or a service's OpenAPI document, can't be read; or `init` wrote nothing: a config file is already there, or it found no database or more than one |
| 3 | A fault in haruspex itself: an internal error, or a file it would write that breaks its own schema ([HAR6045](diagnostics/HAR6045.md)), which it doesn't write |

## Environment variables

| Variable | What it does |
|---|---|
| `NO_COLOR` | Set to anything: no colour, unless `--color always` or `FORCE_COLOR` says otherwise. |
| `FORCE_COLOR` | Set to anything but `0` or `false`: colour even off a terminal. `0` or `false`: no colour. |
| `FORCE_HYPERLINK` | Set to anything but `0` or `false`: codes are links whenever there is colour. `0` or `false`: never. |
| `CI` | Set to anything: no progress, and no links unless `FORCE_HYPERLINK` asks. |
| `TERM` | `dumb`: no colour and no progress. |
| `GITHUB_ACTIONS` | `true`: `--format github` by default. |
| `GITHUB_WORKSPACE` | The folder SARIF and annotations name files from. |
| `NUGET_PACKAGES` | The folder NuGet restores packages to, one of the places a project's package DACPAC is looked for ([configuration](configuration.md)). |
| `WT_SESSION`, `TERM_PROGRAM`, `KITTY_WINDOW_ID`, `KONSOLE_VERSION`, `DOMTERM`, `VTE_VERSION` | Read to tell whether the terminal shows links. |

## Names that are renamed

A command, an option or an environment variable is never removed without warning. Once a release has carried it, a renamed one
still works under its old name, with a warning ([HAR6047](diagnostics/HAR6047.md)) that never changes the exit code, until the
version the warning names. `--help` shows only the new name. An exit code never changes its meaning. The rule, and the list of
everything it covers, are in [what can go, and how you're warned](versioning.md#what-can-go-and-how-youre-warned).

## Colour, links and progress

Only on a terminal, and only where the terminal is known to show them; output to a file, a pipe or a CI log is plain text,
the same bytes on every machine. It is UTF-8, without a byte order mark, whatever the console's code page on Windows, and
haruspex leaves the console's code page as it was.

- **Colour.** `--color always` or `never` decides. Otherwise `FORCE_COLOR`, set to anything but `0` or `false`, colours, and
  set to one of those doesn't; `NO_COLOR`, set to anything, doesn't, as [its convention](https://no-color.org) asks; `TERM=dumb`
  doesn't; and otherwise a stream is coloured when it is a terminal. Standard output and standard error are decided apart.
- **Links.** On a coloured terminal, each diagnostic code is a hyperlink (OSC 8) to its page. A terminal that doesn't support
  them shows the escape as text, and none says whether it does, so links are made only in one that names itself as one that
  does (Windows Terminal, iTerm2, WezTerm, Visual Studio Code, Ghostty, kitty, Konsole, DomTerm, and those built on VTE 0.50
  or later, such as GNOME Terminal), never in CI. `FORCE_HYPERLINK` decides instead, as colour's variables do. Without links,
  a line under a list of codes points to the index of the pages.
- **Progress.** When a run takes more than half a second, a line on standard error says what it is doing
  (`haruspex: inferring 120 procedures (3s)`), redrawn in place and cleared before the report. Only when standard error is a
  terminal, never when `CI` is set, and not with `--quiet`.

## Advanced features

The sections from here on are for some projects, not every one, and each opens with the situation it is for.

## Formats

**For a tool or a CI system that reads the report**, rather than a person. `--format` says who reads the report. The detail
options shape the text alone: the machine formats hold everything.

| Format | For | What it writes |
|---|---|---|
| `text` | a person | The report [a run prints](#what-a-run-prints). The default, except in GitHub Actions. |
| `json` | a tool | One JSON document on standard output for the whole run (below). |
| `sarif` | code scanning | A [SARIF 2.1.0](https://docs.oasis-open.org/sarif/sarif/v2.1.0/sarif-v2.1.0.html) log on standard output. |
| `github` | GitHub Actions | The text, then each error and warning as a workflow command, which GitHub shows as an annotation at its line. The default when `GITHUB_ACTIONS` is `true`. |

A command line that doesn't parse ([HAR6001](diagnostics/HAR6001.md)), such as one with an option haruspex doesn't have, is the exception. It is reported as text on standard
error in every format, with exit code 2 and nothing on standard output, since it can't always be read for its format. Options that can't go together
([HAR6019](diagnostics/HAR6019.md)) are reported in the format asked for.

**JSON.** The document is specified by [`schemas/haruspex.output.schema.json`](../schemas/haruspex.output.schema.json), which
it names in `$schema`: a release at its own tag (`https://haruspex.tools/schemas/v<its version>/...`), any other build on `main`, as
[the configuration](configuration.md) says of the config file's schema. Its `version` is 1: a field may be added without a new version, but one is removed, renamed or given
another meaning only with a new one, so a tool checks it. At the top are the `command`, the run's `exitCode`, `refused` (why
no module ran, when none did), `warnings` (about the command line and the environment, such as a deprecated name,
[HAR6047](diagnostics/HAR6047.md); present only when there is one) and `modules`, one for each module in the order they ran. Each
module has:

| Field | What it is |
|---|---|
| `config` | The config file `--config` named or `--all` found; null when the run looked for one. |
| `out` | The output folder, once settled. |
| `baseline` | The baseline `generate` combined the module with, or `check` judged it against; null when there was none. |
| `exitCode` | The module's exit code. |
| `typed` | How many `procedures` and `queryFiles` it types; null when the run failed before inferring. |
| `written` | The files `generate` wrote, the IR first. |
| `removed` | The files `generate` removed: those the last run's list of files named that this run didn't write ([the files generate removes](configuration.md#the-files-generate-removes)). Empty for `check`. |
| `unknowns` | Their `count`, and `byReason`: each reason as the IR names it, the code of its note, and how many. |
| `sinceLastRun` | For `generate`: `compared` false with `why`, or true with the `changes` (each with its `kind`, such as `became-nullable`, `object`, `path`, `before`, `after` and the `text` the report prints), `newUnknowns`, `resolvedUnknowns` (those gone), `unchangedUnknowns`, `rewritten` (the emitted files whose text changed though no claim did, or that the last run didn't write), `irRewritten` (whether the IR's text did) and `recorded` (the script files whose text the IR records anew). Null for `check`. |
| `acknowledged` | The warnings the config file's `acknowledge` names, each as a diagnostic with its `subject` and `why`. |
| `diagnostics` | Everything else the run found, notes included: each `code`, `severity`, `message`, `file`, `line`, `column` (null where there is none) and `help`, the code's page. |

**SARIF.** One run of the tool `haruspex`, with its version; a rule for each code the run reported, with its title, its page
as `helpUri` and its severity as the default level; and a result for each diagnostic, at its file, line and column. A file is
a URI relative to the repository's root in GitHub Actions (`GITHUB_WORKSPACE`), otherwise to the working directory. Upload it
with GitHub's `upload-sarif` action, or read it with any SARIF viewer.

**GitHub annotations.** Each error and warning becomes `::error` or `::warning`, with its file, line, column and its code and
title as the annotation's title; notes become `::notice` only with `--verbose`, since a module's unknowns would bury its one
error, and GitHub shows only the first few of each kind for a step. Files are named from `GITHUB_WORKSPACE`. Since it is the
default there, a workflow's `haruspex check --all` annotates the pull request with nothing more said.

## `explain`

**For a field whose type, nullability or presence surprises its reader.**
`haruspex explain` says why a field is what it is, from the committed IR alone: an application's repository keeps the IR beside
the generated code, and often not the database's SQL ([decision 0078](decisions/0078-the-ir-says-where-each-field-came-from.md)).
With a field, it prints the field's derivation: the table columns it is read from, then each rule that acted on it, each with
its code and where in the SQL it applied. When that SQL is at hand (the config file's source, a query file beside it) and is the
file the IR was written from (its hash is the one the IR records), the line is printed under the reference; a package's line
only when its SHA-256 is the one the IR recorded, since a package keeps no file names and the line is in its module's own text.
Otherwise the reference stands alone, which is no error: an edited file shows no line rather than the wrong one. So the IR
records each script's hash, and an edit that changes no type (a comment, a blank line) still changes the IR: `check` passes,
since it compares claims, and `generate` says "No claim changed since the last run; the IR records the new text of 1 file".
Run `generate` after such an edit to keep `explain`'s lines. A location is
never followed outside the folder it is looked in, and a control character in a line or a name is printed as an escape.

```text
$ haruspex explain shop.order_summary last_shipped
shop.order_summary last_shipped: datetime (local), datetime2(0), nullable
  from shop.order_line.shipped_at (datetime2(0)), declared at tables/order_line.sql:12:5
    | shipped_at  datetime2(0)  NULL,
  null nullable-column at shop.order_line.shipped_at: the column it reads is declared nullable
    | shipped_at  datetime2(0)  NULL,
  null unmatched-row at procedures/order_summary.sql:13:11: it comes from the optional side of an outer join, which has no row when nothing matches
    | LEFT JOIN shop.order_line AS l ON l.order_id = o.order_id
  null empty-aggregate at procedures/order_summary.sql:11:8: it is an aggregate over rows that may be none, and null over none
    | max(l.shipped_at) AS last_shipped
  to change it: if the data rules it out, declare it in the config file with "nullable": false and why
    in haruspex.json: procedures["shop.order_summary"].paths["[].last_shipped"]
  page nullable-column: https://haruspex.tools/reasons/nullable-column
  …
```

Without a field it lists, a line each, every field of the object whose nullability, presence or type differs from what its
source column declares, and the object's unknowns:

```text
$ haruspex explain shop.order_summary
shop.order_summary: 3 fields differ from what their columns declare.
  line_count    may be null: count-overflow
  total         decimal(38,2), not its column's type; may be null: unmatched-row, empty-aggregate
  last_shipped  may be null: unmatched-row, empty-aggregate
Run haruspex explain shop.order_summary <field> for a field in full.
```

| Argument or option | What it is |
|---|---|
| `object` | The procedure, as `schema.name`, its parts in brackets or not and in any case (`[shop].[Order_Summary]`), two that differ only in case being refused; a query file, by its path; its generated name; or a generated type, by its name (a type a function owns, which several objects reach). |
| `field` | The field's path in the object's results, as the config file's paths are written (`lines[].qty`), but that the `[]` may be left out, a rowset's own `[]` always is, and a result set is named otherwise. With several result sets, the set comes first: by its name (`summary.total`) or, when they have none, its place from 1 (`#2.total`), where the config file writes `results[1]`. `explain` prints the config file's own path under a way out that is an entry there. A parameter with its `@` (`@order_id`). Without it, the object's surprises. |
| `--ir` | The IR file. By default, `haruspex.ir.json` in the config file's output folder. |
| `--config`, `-c` | The config file, which says where the IR and the SQL are. By default, found as `generate` finds it. |
| `--json` | One JSON document for tools, below. |

For a field of a combined IR, written with a baseline, it prints each database's side, labelled with its source as the IR
records it (as the config file named it, relative to its folder: `release/Shop.dacpac`, `database`), with its own derivation, and how the two were combined;
a field both give exactly as it is says so. A key that may be left out whatever its value is said with why, from that field's
own sides, never a cause they contradict: the types of one database joined into this one don't return the key; one leaves it out
when null where the other sends null; or a database's own field may be left out, as a schema it is declared with doesn't require
the key, or, for the baseline, as its types there send the key both ways. Where the IR can't say which of these, it names each it
may be. Where none of them holds, the cause is another of the baseline's types at that place that doesn't return the key: the
candidate's side is always its own type's field, so the type that lacks it can only be the baseline's.
A baseline given as an IR file that records no field's source columns (one a program
wrote through the library may leave them out) says nothing of where its fields came from, and `explain` says so. The codes are the IR's own, each with a page in
[the reasons](reasons/README.md). Asking about something the IR doesn't have is HAR6038, which lists an object's fields or parameters, or suggests the nearest names for an object; no IR to read is
HAR6037. It reads the config file only to find the IR and the SQL, and never reads or fetches a service's OpenAPI document. A config
file with an error is reported as `check` reports it, with exit code 2; with `--ir` the answer is printed all the same, with no line
of SQL and a warning that says why ([HAR6051](diagnostics/HAR6051.md)).

**`--json`** writes one document, specified by [`schemas/haruspex.explain.schema.json`](../schemas/haruspex.explain.schema.json),
which it names in `$schema` and is checked against before it is written (one that breaks it is [HAR6045](diagnostics/HAR6045.md),
exit code 3, and nothing is written). The key without a name, `[""]`, of a row whose several columns have none, is one
document too, whose `fields` are each of those columns in full; the schema refuses several fields in any other.
It holds `version`, 1, which a tool checks: a property may be added without a new version, and one is removed, renamed or given
another meaning only with a new one;
`derived`, which is true, since every IR this haruspex reads can say where a field came from; `object`; and `fields`, each with its `path`, the named `type` it is a field of, its `value` in words, its `sql` type when it
has one, `nullable`, `presence`, whether it is a `surprise`, whether its type differs from its columns' (`typeDiffers`), `from`
(each `column`, `sql`, `at`, and `line` when the SQL is at hand), `nullableBecause` (each `rule`, its `text` and `page`, `at`,
`detail` when the reason says what made it so there, such as a JSON path's steps, `line` when at hand, and whether the rule is one a declaration gives, `declared`), `unknown` when its type is one (`code`,
`text`, `page`), `absent` where its `presence` is `optional`, the sentence that says why, and the `explain` command.
A field named in full adds the config file's `override` when there is one, `sides`
for a combined field (`baseline` and `candidate`, each with its `source`, or `null` where that database doesn't return the
key, and for the baseline whether it says where its fields came from, `derived`) or `sameInBoth` where both give it alike, and
its `waysOut`, with `configPath`, the place in the config file of the entry one of them names. Without a field, `fields`
lists the surprises and `unknowns` the object's (`path`, `reason`, `detail`, `at`, `waysOut`, `configPath`); a parameter gives `parameter` (`name`,
`value`, `sql`, `hasDefault`, `output`, `refusesNull`, and `refusedBy`, each with its `at`, `error` and `line` when at hand, and
`defaultRefused` when its default is a NULL it refuses, or `acceptedBecause` as a field's `nullableBecause`, and
`inferredContent`, the JSON inferred from what the body reads, in words, or `contentNotInferred`, its `because`, `detail`, `at`
and `line` when at hand) instead. A parameter a NULL argument fails
every call of is printed with each error that refuses it ([decision 0158](decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)),
and says that it may not be left out when its default is NULL
([decision 0161](decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md)); one the body tests for NULL that is
still accepted is printed with the reason, `null-accepted`. A parameter the body reads as JSON whose JSON isn't inferred is printed
with the first use that stops it, its line and what to change
([decision 0181](decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)). The vocabulary is the IR's: its codes, its paths and its locations.

`check` points here: a change of a field's claim ends with the `explain` command for it, once `generate` has written the new
IR, and with a baseline given as an IR file, the command that explains the field there too (`--ir`).

## `graph`

`haruspex graph` reads the database's source, as `check` does, and says which object, script and query file reads, writes, runs or names which. It types nothing and writes no file, so it needs neither an output
folder nor a selection. It takes the source from the command line or the config file, and the config file also gives the query files, the references and the collation. **Its output may change until haruspex 1.0.**

By itself it prints how much there is and what can't be told:

```text
haruspex: 4 objects, 1 script, 1 query file and 9 edges.
3 uses can't be told (--json lists each):
  2 may reach any object
    1  SQL in a string that can't be read in full
    1  a procedure or a function that nothing in the project surely has
  1 may reach only an object of a name it gives
    1  a name that nothing in the project surely has, which may be of a kind the graph doesn't have
  0 lead outside the database
0 parts of the source weren't read.
```

The objects are those of the source and those that only a statement makes, not the server's own nor another database's. A script is counted where it does something itself: one that only creates objects isn't.

**`--json`** writes the graph to standard output as one document, specified by [`schemas/haruspex.graph.schema.json`](../schemas/haruspex.graph.schema.json), which it names in `$schema` and is checked against before it is
written (one that breaks it is [HAR6045](diagnostics/HAR6045.md), exit code 3, and nothing is written). To find what depends on a table, take every edge `to` it, and then each entry of `unresolved` and each part of
`unread` that may be about it: one whose `scope` is `any` or `outside`, or whose `names` has its name. **No edge isn't "nothing uses it"**, since SQL that is put together when it runs may use any table. What each
field means is in [the document's README](../src/Haruspex.GraphDocument/README.md), and each reason in [the graph's](../src/Haruspex.SqlServer.Graph/README.md#what-cant-be-told).

A place (`at`) in the source is relative to the source, and one in a query file to the config file's folder, as in the IR.

| Option | What it does |
|---|---|
| `source` | What to read: a folder of `.sql` files, a `.sqlproj` or a `.dacpac`, or several folders read as one database. Overrides the config file's `source`. |
| `--config`, `-c` | The config file; by default, the nearest `haruspex.json`. |
| `--json` | Write the document instead of the counts. |
| `--quiet`, `-q` | Print errors only, and with `--json` the document. |
| `--color` | [As for the other commands](#colour-links-and-progress). |

Errors and warnings go to standard error. What can't be told is no failure: the exit code is 0. A source with an error gives no graph, since one without the file at fault would look whole, and the exit code is 1.
Why the command is so is [decision 0309](decisions/0309-the-graph-has-a-command-of-its-own.md).

## Generating against a baseline

**An application and its database deploy separately**, so a new release of the application may meet the database before its
latest change or after it. With a baseline, the database before, `generate` writes types that work against both: each result
accepts what either database returns, and each function sends only what both procedures take. The types loosen while the two
differ and tighten again when the baseline moves on.

```text
$ haruspex generate --baseline release/database
db/procedures.sql:1:1: warning HAR6034: shop.get_order results[0][]: customerName went and customer_name appeared; if it was renamed, read both until the baseline moves on. The combined type has both keys, each optional.
db/procedures.sql:3:1: error HAR6033: shop.place_order parameters["@channel"]: gained the required parameter @channel, which the baseline's procedure doesn't take: give it a default first, or ship the change in two releases. Until then the module leaves out its function and types, since none works against both databases.
haruspex: 1 change no one function bridges, each procedure left out of the module written. Ship each in two releases.
```

The types are merged rather than given as alternatives: one object type, where a key only one database returns may be left out
and a value is nullable if either's is (the rules are in [the configuration](configuration.md#the-baseline-baseline)). A change no
one function can bridge is an error at its procedure (HAR6033), which the module leaves out, while it is still written for every
other procedure; the run then fails. A key gone with another appeared is said as a possible rename (HAR6034), a procedure only
one database has is left out (HAR6035), and a function whose return shape changes is a warning (HAR6028). An entry of the config
file the baseline's procedure can't take isn't applied to the baseline, and a claim that doesn't hold of it, because its results
can't be listed or its value there is wider, is left out with a warning (HAR6048). The same warning says where results the source
lists can't be listed because the baseline's can't, where a value the source types is unknown in the baseline, and where a
script changes a procedure in only one of the two databases, so that its parameters have no type; the summary
counts those unknowns as "unknown in the baseline only". A declaration the release's inference agrees with is kept where the
baseline needs it to list its results ([HAR4202](diagnostics/HAR4202.md)). The IR written is the combined one, whose `source`
names the baseline, and each module's header says it is combined. Without a baseline, `generate` writes what it always did.

`check` with the same baseline compares the output folder with the combined module, as `generate` with it writes it, so a
config file that names the baseline gives both commands the same one. The baseline is the database itself: its source (the
release's `.dacpac`, or its tag checked out into a folder) or an IR file written without a baseline. A combined IR describes
an application, so it is a baseline for `check --fit-only` only (HAR6036).

## Checking against a baseline

**An application and its database deploy separately**, so for a while the application already running meets the database being
deployed. With a baseline, the database the running application was built against, `check` also fails on each change that
application would fail on, and warns of each it sets aside:

```text
$ haruspex check --baseline release/database
db/procedures.sql:4:1: error HAR6026: shop.list_orders results[0][].customer: became nullable, and the application's schema refuses null. The application already running, built against the baseline, would fail: ship a change it can take first, and this one once it is redeployed.
db/procedures.sql:9:1: warning HAR6027: shop.get_order results[1]: added, and the application ignores a result set after those it knows. The application already running sets it aside until it is redeployed.
haruspex: 1 change the application already running, built against release/database, would fail on. Ship each in two steps: first a change it can take, then the rest once it is redeployed.
```

Each change is said as `check` says a change of claim, with why the running application fails on it or sets it aside: the
rules, for results and for parameters, are in [the configuration](configuration.md#the-baseline-baseline). A change it would
fail on is shipped in two steps (expand, then contract): first one it can take, such as a new column beside the old, then the
rest once it has been redeployed. A function whose return shape changes, one result becoming `{ result1, result2 }`, is a
warning (HAR6028): the running application keeps its own functions, but each call changes when it is next built. A JSON
parameter's content is judged too: a refusal names a value the running application may send that the database fails on
or loses, by the type each key is read into too, and a key it no longer reads is a warning (HAR6049). A changed collation of the database is judged once,
for the `char` and `varchar` text the application sends. `generate --baseline` judges a parameter's SQL type only. `check` doesn't see what
a procedure does with a value of that JSON once it is read, nor `generate` the type it is read into, so where such a procedure may have changed, each names it beside "fits"
([HAR6049](diagnostics/HAR6049.md)).

The baseline is given with `--baseline` or `"baseline"` in the config file, for one module at a time. It is read as a source is,
with the module's config file, or from an IR file this version wrote. The comparison with the output folder is still made,
unless `--fit-only` asks for the fit alone, as the database's side below does. A query file is the application's
own SQL, sent with the text it was built with, so it is judged only against an IR baseline whose text is unchanged; otherwise
the check warns that it isn't (HAR6031). A baseline is never fetched: a step before the check puts it there. Two
recipes for GitHub Actions, one for each side. Both assume that haruspex is among the application's `devDependencies`, so that
`npm ci` installs it: from npm once 0.1.0 is there, or until then from the tarballs of a preview committed beside it. Each pins its actions by commit, with the version in a comment, as haruspex's
own workflow does, since a tag can be moved.

**The application's side**: the database as of the last release, checked out from its tag into a folder, beside the change.
It assumes that each release has a tag, and that one is an ancestor of the change: where none is, `git describe` fails, and the
job with it. The same baseline makes the module's types work against both databases, so the module a developer generates with
it, and commits, is the one the check compares with.

```yaml
name: database
on: pull_request
permissions:
  contents: read
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          fetch-depth: 0             # the tags, to find the last release
          persist-credentials: false
      - uses: actions/setup-node@949feb2413d6458794dcd2491c4babbbce0c15c1 # v7.1.0
        with:
          node-version: lts/*
      - run: npm ci
      - name: The database as last released
        run: git worktree add --detach release "$(git describe --tags --abbrev=0)"
      - run: npx haruspex check --baseline release/database
```

With `"baseline": "release/database"` in `haruspex.json`, the last step is `npx haruspex check`. A release pipeline that keeps
the database's `.dacpac` can download that instead, and name it as the baseline. A developer generates with the same baseline,
checked out the same way (`git worktree add --detach release <tag>`), so the committed module is the combined one; after a
release, the baseline moves on to it, and the types tighten.

**The database's side**: a database with its own repository checks each application that uses it, with the application's
config file and its committed IR as the baseline, and refuses a deploy that would break one of them already running. The
check uses `--fit-only`, so only the fit is judged, not whether the module is current. Each application is
checked out at the commit that is deployed (here its default branch), and its own pinned haruspex is run, so its IR is of the
version that reads it.

```yaml
name: applications
on: pull_request
permissions:
  contents: read
jobs:
  check:
    runs-on: ubuntu-latest
    strategy:
      matrix:
        application: [your-org/shop-web, your-org/warehouse]
    steps:
      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          path: database
          persist-credentials: false
      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          repository: ${{ matrix.application }}
          path: application
          persist-credentials: false
          # A private repository needs a token that can read it: token: ${{ secrets.APPLICATIONS_TOKEN }}
      - uses: actions/setup-node@949feb2413d6458794dcd2491c4babbbce0c15c1 # v7.1.0
        with:
          node-version: lts/*
      - run: npm ci
        working-directory: application
      - run: npx haruspex check ../database/Shop.sqlproj --baseline src/db/haruspex.ir.json --fit-only
        working-directory: application
```

Here `src/db` is the application's `out`, and `../database/Shop.sqlproj` replaces its `source` for the run. An application
generated with a baseline commits the combined IR, which says what the application accepts against either database, and is
the right baseline here.
