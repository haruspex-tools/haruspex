# Contributing to haruspex

Thank you for considering a contribution. This page says how the project is built and tested, and the
few conventions that keep it trustworthy.

## The principle every change must keep

**Never claim more than the engine guarantees.** A field reported as non-null must never be null, and a
reported shape must hold for every value SQL Server can produce. When a construct is not understood,
the answer is an *unknown with a reason*, never a guess. A user forgives a tool that is sometimes too
cautious, but not one that is confidently wrong, because that error surfaces at runtime in their code.
A change that types more fields by guessing will not be accepted.

## Test first

Every change starts with a failing test.

- **A new SQL construct** gets a small fixture (invented SQL, a folder in `tests/fixtures/` laid out as
  [its README](tests/fixtures/README.md) says) and a snapshot of the IR and of the generated Zod, in the fixture's `expected/` folder. Write the fixture and the test, run it, and check that the snapshot the
  test proposes (`*.received.*`) is what SQL Server would really do, before accepting it as
  `*.verified.*` (rename it, or rerun with `HARUSPEX_ACCEPT=1`). The snapshot is the claim, so review it
  as carefully as code. The helper is described in `tests/Haruspex.Tests/Snapshotting/README.md`.
- **A bug** gets a test that reproduces it before the fix.
- **A test's name is a sentence** saying what it proves, at least three words joined by underscores
  (`Separates_absent_keys_from_null_values`, never `Ir`). `TestNameTests` (in `tests/Shared`) checks every test in both projects.
- Fixtures are invented. The one exception is the README's showcase: `wide-world-importers` and `adventure-works` copy
  tables from Microsoft's MIT-licensed sample databases, with the licence beside them. Never copy schema or code from a real
  organisation's database into this repository, even in a test.

## Decision context lives with the code

When a line of code is there for a non-obvious reason (an engine rule, a soundness argument, a
compatibility constraint), say why in a short comment beside it, or in a `README.md` in the same folder
when it needs more room. A reviewer should not need the commit history or an issue thread to understand
why the code is the way it is. Comments say *why*, not *what*.

A design decision with alternatives worth recording gets a record in [the decision log](docs/decisions/README.md), and
the code links it. An idea a reader needs in order to understand a layer is explained in
[the guide](docs/internals/README.md), and a change to the code it describes updates its chapter in the same pull request.

## Building and testing

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Node.js (LTS) is optional: without it,
every test that needs it is skipped, about 200 in all, each with a message saying so. They compile and run the generated TypeScript,
validate the generated schemas, and check the npm packages and the site. Install it before you change an emitter, a schema or the
packaging. `HARUSPEX_REQUIRE_NODE=1` makes a missing Node a failure.

```sh
dotnet build
dotnet test
```

The build treats warnings as errors, with nullable reference types and every SDK analyser on
(`AnalysisLevel` `latest-all`). Code style is part of the build too: every style rule is a warning, so a
file that `dotnet format` would change does not build. The house style, and the few rules turned off with the
reason for each, are in `.editorconfig`. Before committing, run:

```sh
dotnet format
```

CI builds and runs the unit tests on Windows, macOS and Linux, since haruspex must write the same bytes on each; the
differential tests run on Linux alone, where SQL Server's container does, on SQL Server 2025 and on 2022, in three parts each,
all at once and each with a server of its own. A new test class runs in the third part unless `ci.yml` lists it for another. CI
also compiles the command line ahead of time for each platform (Native AOT, `-p:HaruspexNativeAot=true`), so a change that
breaks trimming or AOT fails there, runs each binary once on the example application, checks that each Linux binary needs no
newer glibc and no higher x86-64 level than [packaging/npm](packaging/npm/README.md) says, and keeps it, with the licences that
go with it, as an artifact of the run. From those binaries it packs the npm tarballs
([packaging/npm](packaging/npm/README.md)), installs them into an empty project on each platform, and runs the command there.
It runs `dotnet format --verify-no-changes` after the build, and lints the workflow files with `actionlint` and `zizmor`.
It runs on each push to `main` and each pull request, weekly on `main`, and by hand on any branch pushed to GitHub
(`gh workflow run CI --ref <branch>`), which tests a change before it reaches `main`.
A second workflow, `site.yml`, builds haruspex.tools and deploys it to GitHub Pages from `main` and from release tags
([site](site/README.md)).
Every relative link in the repository's Markdown, anchors included, must resolve; `MarkdownLinkTests` checks
them.
Package versions are central (`Directory.Packages.props`) and locked (`packages.lock.json`, committed).
To add or update a package, change `Directory.Packages.props`, run `dotnet restore --force-evaluate`,
and commit the updated lock files with the change. Dependency updates are read by hand, never merged
automatically. A known vulnerability in any package restored, a test's transitive one included, fails the restore on purpose:
NuGet reports it as NU1901 to NU1904, and the build treats those warnings as errors, as it does every other. So an advisory
published today fails the restore of every commit, old ones too. CI runs weekly, as well as on each change, so that the
maintainer's run meets it first, and the fix is a commit that updates or pins the package. To work past one until then, or to
build an old commit for a bisect, set `NuGetAudit=false` in the environment (`NuGetAudit=false dotnet test`), which turns the
audit off for every command run with it, on any commit; a later command without it fails again. CI never sets it. A package the command line is built from goes into its native binary, so its licence goes with every copy:
commit its licence text from upstream in [packaging/licenses](packaging/licenses/README.md), whose README says how, and
`LicenseTests` fails until it is there.

The emit-check test (`tests/emit-check`) writes the Zod generated from the fixtures and compiles it with
`tsc --noEmit` (strict) against a pinned `zod`, and `tests/emit-lint` lints the same modules with ESLint's recommended rules
and typescript-eslint's strict and stylistic sets, without types and with them, failing on any warning
([decision 0062](docs/decisions/0062-generated-files-pass-typescript-eslint-s-strict-rules-with-no-disable-header.md)). Each
runs `npm ci` in its folder the first time, and again when its `package-lock.json` has changed since. The lint has a
package of its own because typescript-eslint reads TypeScript through the compiler's JavaScript API, which the TypeScript
the emit check compiles with no longer has. The example application, `examples/greenhouse`, is compiled the same way
against the module committed beside it (`ExampleAppTests`). The same package holds
`tests/emit-check/src/declared-bounds.mjs`, through which `DeclaredBoundsAgreementTests` gives the generated check of a
parameter's declared bounds doubles and reads its verdicts and the text it sends,
`tests/emit-check/src/multiple-of.mjs`, the evidence that neither Zod's check of a decimal's step nor the
one a module defines refuses a true multiple, `tests/emit-check/src/json-text-once.mjs`, the evidence that the JSON text
helper builds its content's schema once,
`tests/emit-check/src/schema-verdicts.mjs`, the evidence that the generated schemas refuse the forms SQL Server and the driver
never hand over,
`tests/emit-check/src/conformance.mjs`, which runs the IR package's conformance kit over the Zod, Valibot and JSON Schema snapshots and over
faults planted in them, `tests/emit-check/src/conformance-view.mjs`, through which the differential tests hold what that kit hands a
backend to what the driver does,
`tests/emit-check/src/accept.mjs`, through which the differential tests run real output into the generated schemas,
`tests/emit-check/src/accept-json-schema.mjs`, through which they validate the same output against the generated JSON Schema
with Ajv, `tests/emit-check/src/meta-schema.mjs`, which checks every generated JSON Schema, the IR's and the config file's, against the draft 2020-12
meta-schema and compiles it in Ajv's strict mode, `tests/emit-check/src/verdicts.mjs`, which gives Ajv's verdict on each IR file
and config file the tests hold a schema and its reader to, and `tests/emit-check/src/driver.mjs`, through which they call the database with the pinned mssql driver, and
`tests/emit-check/src/functions.mjs`, through which they call it through the generated functions. CI sets
`HARUSPEX_REQUIRE_NODE=1`, which turns a missing Node into a failure rather than a skip. A test gives a script the folder it
wrote its files to, never a list of the files: Windows refuses a command line past a fixed length, so the tests refuse one past
cmd.exe's 8,191 characters on every platform, and a list that grows with the fixtures fails on the machine it is written on.

### Differential tests against SQL Server

`tests/Haruspex.DifferentialTests` deploys the fixtures into a real SQL Server, seeds them, runs every
procedure and checks the output against the inferred IR; its `README.md` explains how. It needs a SQL
Server, found in this order:

1. `HARUSPEX_TEST_SQLSERVER`, a connection string to a server of your own. Each run creates a database
   with a random name (`haruspex_test_…`) and drops it afterwards, even when tests fail, so the login needs
   rights to create and drop databases. **Never point it at a shared server or one holding real data.**
2. Otherwise Testcontainers starts SQL Server in Docker, which needs Docker reachable through a local
   socket, a named pipe or TCP. It cannot use a Docker host reached over SSH.
3. Otherwise these tests are skipped, saying why. CI sets `HARUSPEX_REQUIRE_SQLSERVER=1` on Linux, which turns the
   skip into a failure.

A container is of SQL Server 2025 unless `HARUSPEX_TEST_SQLSERVER_VERSION` is `2022`. CI runs these tests on both, leaving out on 2022
what it lacks: the tests listed as skipped there, the fixtures' procedures it refuses and single lines within a test. So a test that
needs what 2022 lacks has to say so (that `README.md`, "SQL Server 2022").

SQL Server's images are x64 only, so on an Apple Silicon Mac, or wherever Docker is on another machine, a
long-running server of your own is the simplest route. On any x64 machine with Docker:

```sh
docker run -d --name haruspex-mssql --restart unless-stopped \
  -p 14330:1433 -e ACCEPT_EULA=Y -e MSSQL_PID=Developer \
  -e MSSQL_SA_PASSWORD="$(openssl rand -base64 48 | tr -dc 'A-Za-z0-9' | head -c 32)Aa1" \
  mcr.microsoft.com/mssql/server:2025-CU10-ubuntu-24.04
```

Read the password back with `docker exec haruspex-mssql printenv MSSQL_SA_PASSWORD`, keep it in a file
outside the repository that only you can read, and export the connection string from there before testing:

```sh
export HARUSPEX_TEST_SQLSERVER='Server=<host>,14330;User ID=sa;Password=<password>;Encrypt=true;TrustServerCertificate=true'
```

Use the same image as `SqlServerFixture.Image`, so local runs see what CI sees on 2025. `TrustServerCertificate`
is there because the container's certificate is self-signed; use it only for a server of your own.

Beside the fixtures, the query maker generates schemas, data and procedures from a seed and holds haruspex's claims of them to a
server found in the same way. Its nightly run uses SQL Server 2025 alone. Run a batch after a change to inference that touches a common form
([how](tests/Haruspex.DifferentialTests/QueryMaker/README.md#running-a-batch)); it takes a minute or two. A wrong claim it finds is fixed,
or kept as an open case with its reason.

To run the tool from source:

```sh
dotnet run --project src/Haruspex.Cli -- generate tests/fixtures/orders/database --include 'sales.*' --out out
cd tests/fixtures/shop && dotnet run --project ../../../src/Haruspex.Cli -- generate --out ../../../out/shop  # with its haruspex.json
```

### Coverage on public corpora

`tests/corpus` holds two of Microsoft's sample databases, vendored at a pinned commit, and `CorpusFiguresTests` writes what
haruspex makes of them to [docs/corpus-figures.md](docs/corpus-figures.md). Every other public corpus is fetched into a
folder outside the checkout, and `CorpusHarvestTests` writes its figures, with the harvest that ranks what every corpus shows
haruspex missing, to [docs/corpus-harvest.md](docs/corpus-harvest.md). Fetch them once, before testing (it needs git):

```sh
node tests/corpus/fetch.mjs
```

Without them, the tests that need them are skipped, saying so. A change that types more or less of a corpus fails its page's
test until the page is rewritten with `HARUSPEX_ACCEPT=1`; commit the page with the change, and say in the commit why the
figures moved. A figure in any other public text is copied from these pages, never measured elsewhere
([decision 0020](docs/decisions/0020-public-figures-come-from-public-corpora.md)). How the corpora are kept, fetched and
refreshed is in [tests/corpus/README.md](tests/corpus/README.md).

**A change that lowers a figure below the coverage bar says why, or doesn't merge.** `CoverageBarTests` holds every corpus to
its floor in `tests/corpus/coverage-bar.json`, and the corpora written as applications' databases to 1.0's promise, whatever
the pages say. To lower a floor, append an entry with the new counts and a reason naming the decision or the change; lowering the
promise needs a decision of its own. When a change types more, raise the floors it passes in the same commit
([decision 0172](docs/decisions/0172-a-coverage-bar-that-can-t-fall-unnoticed.md);
[how](tests/corpus/README.md#the-coverage-bar)).

### Adding a corpus

A corpus is added by fetching it, not by copying it into the repository: one entry in `tests/corpus/fetched.json` and the
rewritten harvest are the whole change.

1. **Check its licence.** It must be public, and its licence or terms must allow downloading it for analysis. A repository
   with no licence is a pause, not a yes: all rights are reserved, and publishing counts from it is the project's act, so ask
   the maintainer first. A copyleft licence is fine, since none of the corpus's code is committed.
2. **Add its entry** to `tests/corpus/fetched.json`, in the format
   [the corpus README](tests/corpus/README.md#the-manifest) gives: an `id`, its name and kind, the repository, the licence
   and its notices, the paths to take, how to read it, and what it is. Leave `commit`, `committed` and `files` empty.
3. **Pin it**, which fills them in and fetches it:

   ```sh
   node tests/corpus/fetch.mjs pin <id> <ref>
   ```

4. **Account for every script.** `FetchedCorpusManifestTests` fails until each script fetched is read or left out in
   `leftOut` with a reason. Leave a script out only for a reason the harvest can state, such as a file that defines its
   objects a second time.
5. **Rewrite the harvest** with `HARUSPEX_ACCEPT=1 dotnet test --filter CorpusHarvestTests`, and read it. The page heads each
   corpus with its name, so if `tests/prose/check.sh` flags the name, add it to `.cspell/words.txt` and to the heading
   exceptions in `.vale/styles/haruspex/Headings.yml`, beside the other corpora's, since it is a name.
6. **Commit the entry and the page together.** Nothing else from the corpus is committed: not its code, nor
   the IR or Zod haruspex makes of it. A name from it is committed only in the manifest's file paths and, for a corpus under a
   permissive licence, in the `reason` of a lowered floor that needs it. A gap it shows becomes a fixture of invented SQL, never a copy of its code.

## Writing

Everything a reader reads (the Markdown, XML documentation, comments and diagnostics) follows the house style in
[docs/style.md](docs/style.md): British spelling, plain words, sentence-case headings, the project's fixed terms.
Tools check the rules its last table assigns to them: cspell the spelling, Vale the style, and Mermaid that every
diagram parses. Run all three before committing a change to prose:

```sh
tests/prose/check.sh
```

A change to the config file, the command line, the IR or the generated code adds what a user has to do about it to the next
release's row in [the upgrade guide](docs/upgrading.md), in the same change. One that finds SQL Server answering
differently at another compatibility level adds a row to [the versions page](docs/sql-server-versions.md) and its list.

Two tests hold the guide, the decision log and the READMEs to the code: every code reference in them must resolve
(`CodeReferenceTests`), and every worked example is run and its output compared (`WorkedExampleTests`). The conventions
they check are in [the guide's index](docs/internals/README.md#how-the-guide-is-kept-true).

It needs Node, and Vale 3.24.0 on the `PATH` or Docker with a local socket to run Vale's image. CI runs the same
script. [tests/prose/README.md](tests/prose/README.md) says what to do when a check is wrong rather than the text:
a real term goes in the project dictionary, never a misspelling.

## Where a construct's tests are

The tests are laid out like the code. `tests/Haruspex.Tests` has a folder per layer, named as the layer is
(`tests/Haruspex.Tests/Inference`, `tests/Haruspex.Tests/Emit.Zod` and the rest), beside folders for the tests of the
repository itself: its architecture, its documentation, the corpus, the fixtures and the snapshot helper. One project
with a folder per layer, rather than a test project per layer: the Inference tests, the most numerous, reach their layer
through `SqlProject` and the fixtures, which compose every layer, and one project builds and runs them once. The
architecture test, not the project boundary, is what keeps the layers apart. Outside Inference a test class is named for
the type it tests (`ConfigReaderTests` tests `ConfigReader`). Inside Inference it is named for a **construct family**,
the group of SQL constructs one part of the inference handles, and that one name leads to everything else about it:

| What | Where | Named |
|---|---|---|
| Unit tests | `tests/Haruspex.Tests/Inference` | `<Family>Tests`; when the class is large, one partial part per construct, named for it: `ExecTests.InsertExec.cs`, and the family's checks of the IR and Zod it writes, as a whole, in a part of their own, `ExecTests.Zod.cs` or `RefinementTests.IrAndZod.cs` |
| Observation tests, one engine rule each | `tests/Haruspex.DifferentialTests` | `<Family>ObservationTests`, each test named for the rule it observes |
| The reference | `src/Haruspex.SqlServer.Inference/README.md` | a section per construct, which names its code and its observation tests |
| The fixture | `tests/fixtures/<domain>` | for its invented domain (`calls` is a bakery); its README's first sentence names its constructs |

So a rule's unit test is found from the construct's name, and the rule's observation from the unit test's class. A new
construct joins its family's classes, or starts a family with all four. A class of either kind over about 400 lines is
split into parts along the constructs it covers. The families today:

| Family | Unit tests | Observation tests | Fixture | Reference section |
|---|---|---|---|---|
| Statement flow | `StatementFlowTests` | `StatementFlowObservationTests` | `tests/fixtures/flow` | "The state", "Result sets are positional", "CTEs" |
| Calls | `ExecTests`, `DeclaredNotNullTests` | `ExecObservationTests`, `DeclaredNotNullObservationTests`, `ResultSetGridTests` | `tests/fixtures/calls` | "Calls" |
| Numbered procedures | `NumberedProcedureTests` | `NumberedProcedureObservationTests` | none | "Calls", [decision 0213](docs/decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md) |
| Refinement | `RefinementTests` | `RefinementObservationTests` | `tests/fixtures/refine` | "Refinement" |
| Writes | `DmlTests` | `DmlObservationTests`, `DdlTriggerObservationTests` | `tests/fixtures/dml` | "DML", "Triggers", "Cursors" |
| APPLY and views | `ApplyViewTests` | `ApplyViewObservationTests` | `tests/fixtures/apply` | "APPLY", "Views" |
| PIVOT and UNPIVOT | `PivotTests`, `LostRowTests` | `PivotObservationTests`, `LostRowObservationTests` | `tests/fixtures/pivots` | "PIVOT and UNPIVOT" |
| Expressions | `ExpressionTests`, with `LineContinuationTests` in `tests/Haruspex.Tests/Syntax` | `ExpressionObservationTests`, `BitwiseGridTests`, `OperatorGroupingObservationTests`, `LineContinuationObservationTests` | `tests/fixtures/tabs` | "Expressions", "Literals" |
| Numbers | `NumericTests` | `NumericObservationTests`, `ArithmeticGridTests` | `tests/fixtures/ledger` | "Decimal arithmetic", "Numeric functions" |
| Compound assignments | `CompoundAssignmentTests` | `CompoundAssignmentObservationTests`, `ColumnCompoundAssignmentObservationTests`, `SetColumnObservationTests` | `tests/fixtures/flow` | "A compound assignment", [decision 0224](docs/decisions/0224-a-compound-assignment-is-its-operation-converted-to-the-variable-s-type.md), [decision 0227](docs/decisions/0227-a-compound-assignment-to-a-column-is-its-operation-stored-in-the-column.md) |
| Statements that always fail | `FailingStatementTests` | `FailingStatementObservationTests` | none | "The state", [decision 0263](docs/decisions/0263-a-statement-that-always-fails-is-warned-of.md) |
| Objects the server refuses to create | `RefusedObjectTests` | `RefusedObjectObservationTests`, `RefusedDerivedTableObservationTests`, `RefusedParseObservationTests`, `RefusedDocumentObservationTests`, `RefusedOperatorObservationTests`, `RefusedColumnOperatorObservationTests`, `RefusedVariableBesideColumnObservationTests`, `UndeclaredVariableObservationTests`, `RefusedVariableTypeObservationTests`, `SetOfAnotherSourceObservationTests`, `MergeReadObservationTests`, `RecursiveTargetObservationTests`, `BinaryAndDateTimeObservationTests`, `RefusedConstantObservationTests`, `RefusedConversionObservationTests`, `RefusedTableObservationTests`, `RefusedQueryObservationTests`, `RefusedTypeObservationTests`, `RefusedScriptObservationTests`, `OperandPairGridTests`, `OperandTypeObservationTests`, `CastGridTests`, `ArgumentTypeGridTests`, `ComparedTypeObservationTests`, `SetOperationOrderObservationTests`, `UnsaidErrorOrderObservationTests`, `RefusedExpressionObservationTests`, `RefusedClauseObservationTests`, `RefusedRowsetObservationTests`, `XmlMethodCallObservationTests`, `RefusedXmlMethodObservationTests`, `RefusedXmlDocumentObservationTests`, `RefusedWriteObservationTests`, `QueryFileRefusalObservationTests`, `RefusedCollationObservationTests`, `CollationSweepObservationTests`, `ClrValueObservationTests` | none | "Objects the server refuses to create", [decision 0225](docs/decisions/0225-an-object-sql-server-refuses-to-create-is-warned-of.md), [decision 0232](docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md), [decision 0233](docs/decisions/0233-an-operator-the-server-refuses-refuses-its-module.md), [decision 0234](docs/decisions/0234-what-else-sql-server-refuses-at-create-refuses-its-module.md), [decision 0235](docs/decisions/0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md), [decision 0236](docs/decisions/0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md), [decision 0257](docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md), [decision 0301](docs/decisions/0301-a-value-of-a-clr-type-keeps-its-type.md) |
| CASE and its kin | `CaseTests` | `CaseObservationTests` | `tests/fixtures/cases` | "CASE, IIF, CHOOSE and NULLIF", "COALESCE and ISNULL over JSON" |
| A column that is only `NULL` | `NullColumnTests` | `NullColumnObservationTests`, `OperandTypeObservationTests` | none | "A column that is only NULL" |
| What the server folds | `FoldingTests`, `QueryLevelTests` | `FoldingObservationTests` | `tests/fixtures/folds` | "What the server folds" |
| Built-in functions | `FunctionTests` | `FunctionObservationTests` | `tests/fixtures/funcs` | "Built-in functions", "Window functions" |
| How long a string cut by characters is | `CharacterWidthTests` | `CutStringObservationTests` | `tests/fixtures/funcs` | "Lengths counted in characters", [decision 0243](docs/decisions/0243-a-string-cut-by-characters-is-as-long-as-its-collation-allows.md) |
| A call's clauses, and `COLLATE` | `FunctionTests` (`FunctionTests.Clauses.cs`), `ClauseTableTests` | `ClauseObservationTests` | `tests/fixtures/funcs` | "Clauses" |
| Functions of a type haruspex has no scalar model of | `OpaqueFunctionTests` | `OpaqueFunctionObservationTests` | none | "Built-in functions", "Window functions" |
| Table-valued functions | `TableFunctionTests` | `TableFunctionObservationTests` | `tests/fixtures/tabs` | "Table-valued functions" |
| A function of the project's named like a built-in rowset function | `OwnRowsetFunctionTests` | `OwnRowsetFunctionObservationTests` | none | "Table-valued functions", [decision 0294](docs/decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md) |
| A function's parameter that its body assigns | `AssignedParameterTests` | `AssignedParameterObservationTests` | none | "Table-valued functions", [decision 0284](docs/decisions/0284-a-parameter-holds-its-argument-until-the-body-assigns-it.md) |
| CLR functions | `ClrFunctionTests` | `ClrFunctionObservationTests` | none | "CLR functions", [decision 0148](docs/decisions/0148-a-clr-function-is-typed-from-its-declaration.md) |
| A value the server may compute again | `ComputedAgainTests`, `ComputedAgainValueSetTests`, `ComputedForEachUseTests`, `UnreadCalleeTests`, `UnreadSourceTests` | `ComputedAgainObservationTests`, `ComputedForEachUseObservationTests` | none | "CLR functions", [decision 0150](docs/decisions/0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md) |
| What a filter proves of a column's value | `FilterValueTests` | `FilterValueObservationTests` | `tests/fixtures/sets` | "Refinement", [decision 0153](docs/decisions/0153-a-filter-proves-the-values-it-compares-a-column-with.md) |
| Grouped expressions in subtotal rows | `GroupedExpressionTests` | `GroupedExpressionObservationTests` | none | "Refinement", [decision 0269](docs/decisions/0269-a-grouped-expression-is-null-in-a-subtotal-row.md) |
| What `GROUPING` proves in subtotal rows | `GroupingProofTests` | `GroupingProofObservationTests` | none | "Refinement", [decision 0283](docs/decisions/0283-grouping-proves-that-a-row-does-not-total-over-an-item.md) |
| Parameters a guard refuses NULL | `NullArgumentTests` | `StatementFlowObservationTests` (`StatementFlowObservationTests.Refusals.cs`, `StatementFlowObservationTests.Raises.cs`), `MssqlDriverObservationTests` | `tests/fixtures/wicket` | "Parameters a guard refuses NULL", "Conditions that can't raise", [decision 0158](docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md), [decision 0161](docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md) |
| What a declared temporary table or table variable holds | `StoredFactsTests` | `StoredFactsObservationTests` | `tests/fixtures/scopes`, `tests/fixtures/sets` | "What a declared column stores", [decision 0155](docs/decisions/0155-a-declared-table-holds-what-its-writes-stored.md) |
| How many rows a body's own table has | `OneRowTableTests`, `HeldRowsTests` | `OneRowTableObservationTests`, `GuaranteeObservationTests` | none | "How many rows a body's own table has", [decision 0262](docs/decisions/0262-a-body-s-own-table-filled-once-with-one-row-has-one-at-most.md) |
| Full-text table functions | `FullTextTests` | `FullTextObservationTests` | `tests/fixtures/glossary` | "Full-text table functions", [decision 0135](docs/decisions/0135-a-full-text-search-s-key-is-its-key-column-s-type-and-its-rank-is-nullable.md) |
| Set operations and joins | `SetJoinTests` | `SetJoinObservationTests` | `tests/fixtures/sets` | "Set operations", "CROSS JOIN and FULL OUTER JOIN", "OPENJSON" |
| Combining types | `SetTypeTests` | `SetTypeObservationTests`, `SetTypeGridTests` | `tests/fixtures/bazaar` | "Combining types" |
| JSON traced | `JsonTracingTests` | `JsonTracingObservationTests` | `tests/fixtures/kits` | "JSON built here, traced", "OPENJSON" |
| JSON keys and JSON and XML paths without `N` | `JsonOtherTextTests`, `XmlSchemaTests` | `JsonTracingObservationTests`, `XmlSchemaObservationTests` | none | "Paths into JSON", "XML values" |
| JSON text that is cut | `JsonTextCutTests` | `JsonTextCutObservationTests` | none | "JSON text that is cut" |
| Text written raw into JSON | `RawJsonTests` | `RawJsonObservationTests` | none | "Text written raw into JSON", [decision 0249](docs/decisions/0249-a-document-is-json-only-where-no-value-may-be-written-raw.md) |
| JSON assembled as text | `JsonAssembledTests` | `JsonAssembledObservationTests` | `tests/fixtures/beads` | "JSON assembled as text" |
| `FOR JSON AUTO` and `ROOT` | `ForJsonAutoTests` | `ForJsonObservationTests` (`ForJsonObservationTests.Auto.cs`) | `tests/fixtures/nests` | "FOR JSON AUTO and ROOT", [decision 0144](docs/decisions/0144-for-json-auto-is-typed-from-observed-nesting.md) |
| JSON constructors | `JsonConstructorTests` | `JsonConstructorObservationTests` | `tests/fixtures/payloads` | "JSON constructors" |
| The type of JSON | `JsonConstructorTests` | `JsonTypeObservationTests` | none | "The type of JSON" |
| Functions that return JSON | `JsonFunctionTests` | `JsonFunctionObservationTests` | `tests/fixtures/trees` | the guide's [Summaries and recursion](docs/internals/07-summaries-and-recursion.md) |
| JSON declared for a column | `DeclaredColumnTests` | `DeclaredColumnObservationTests` | `tests/fixtures/parcels` | "JSON declared for a column", [decision 0093](docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md) |
| Calls to REST endpoints | `RestEndpointTests`, `UrlTemplateTests` | `RestEndpointObservationTests` | `tests/fixtures/tariffs` | "Calls to REST endpoints", [decision 0140](docs/decisions/0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md) |
| JSON Schema named in the SQL | `ColumnAnnotationTests`, with `PackagePropertiesTests` in `tests/Haruspex.Tests/Sources` | `ColumnAnnotationObservationTests` | `tests/fixtures/parcels` (`route`) | [decision 0141](docs/decisions/0141-a-column-s-json-schema-may-be-named-in-the-sql.md) |
| JSON declared for a parameter | `ParameterDeclarationTests` | `ParameterJsonObservationTests` | `tests/fixtures/parcels` (`quote_options`) | "JSON declared for a parameter", [decision 0143](docs/decisions/0143-a-parameter-s-json-may-be-declared.md) |
| JSON inferred for a parameter | `ParameterReadTests`, `CalleeReadTests` | `ParameterReadObservationTests`, `CalleeReadObservationTests` | `tests/fixtures/crates` | "JSON inferred for a parameter", [decision 0181](docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md) |
| A declared JSON parameter the procedure refuses | `DeclaredContradictionTests`, `DeclaredSchemaCheckTests` | `DeclaredContradictionObservationTests`, `DeclaredRangeObservationTests` | `tests/fixtures/waybills`, `tests/fixtures/scales` | "A declared parameter the procedure refuses", [decision 0183](docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md) |
| A declared integer, checked whole before it is sent | `DeclaredIntegerTests`, `ZodDeclaredIntegerTests` | `DeclaredIntegerObservationTests` | `tests/fixtures/scales`, `tests/fixtures/waybills` | [decision 0190](docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md) |
| A declared step, checked before it is sent | `DeclaredStepTests`, `ZodDeclaredStepTests`, `DeclaredStepAgreementTests` | `DeclaredRoundingObservationTests`, `MssqlFunctionTests` | `tests/fixtures/scales` | [decision 0194](docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md) |
| A `json` parameter's numbers, checked as the type keeps them | `JsonTypeNumbersTests`, `ZodParametersTests` | `JsonTypeNumberObservationTests`, `MssqlFunctionTests` | `tests/fixtures/scales` (`log_tare`) | [decision 0195](docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md) |
| A `json` value's text, checked for what the server refuses | `JsonTextTests`, `ZodParametersTests` | `JsonTextObservationTests`, `MssqlFunctionTests` | `tests/fixtures/till` (`add_lines`) | [decision 0203](docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md) |
| A declared JSON number a read changes | `DeclaredRoundingTests`, `DeclaredSchemaCheckTests` | `DeclaredRoundingObservationTests` | `tests/fixtures/scales`, `tests/fixtures/waybills` | "A declared parameter the procedure changes", [decision 0192](docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md) |
| JSON declared for a CLR function | `ClrFunctionJsonTests` | `ClrJsonObservationTests` | `tests/fixtures/relays` | "CLR functions", [decision 0151](docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md) |
| Results declared in the SQL | `ResultsAnnotationTests` | `ClrResultsObservationTests` | | [decision 0152](docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md) |
| JSON in `varchar` text, through its code page | `CodePageReadTests`, `CodePageTextTests` | `CodePageObservationTests` | none | "JSON declared for a column", [decision 0145](docs/decisions/0145-varchar-json-is-read-through-its-code-page.md) |
| A key a writer may escape, read by a path | `EscapedKeyTests`, `KeySpellingTests` | `EscapedKeyObservationTests` | none | "Paths into JSON", [decision 0147](docs/decisions/0147-a-key-a-writer-may-escape-may-be-missing-from-a-path.md) |
| What a project assumes | `AssumedScansTests`, `AssumedTests` | `GuaranteeObservationTests` | `tests/fixtures/ferry` | [decision 0245](docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md) |
| Read uncommitted | `ReadUncommittedTests` | `ReadUncommittedObservationTests` | `tests/fixtures/tabs` | [decision 0016](docs/decisions/0016-visible-read-uncommitted-drops-key-claims.md) |
| Rows no constraint judged | `RowsNotJudgedTests` | `GuaranteeObservationTests` | `tests/fixtures/apply` | [decision 0251](docs/decisions/0251-a-row-no-constraint-judged-keeps-its-columns-types.md) |
| Reads by a scan | `ScannedReadTests`, `RepeatedLookupTests`, `WrappedLookupTests`, `RepeatedRowsTests`, `KeyScanTests`, `KeyScansTests`, `HintedCteTests`, `CalledByDatabaseTests` | `GuaranteeObservationTests` | `tests/fixtures/apply`, `tests/fixtures/silo` | [decision 0242](docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md) |
| The type that reads a key of a parameter's JSON, compared with a baseline's | `IrFitTests` (`IrFitTests.KeyReads.cs`) | `KeyReadTypeObservationTests`, `KeyReadValueObservationTests`, `BaselineFitTests` (`BaselineFitTests.Content.cs`) | none | [decision 0185](docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md), [decision 0241](docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md) |
| The database's collation in the IR, compared with a baseline's | `IrDatabaseCollationTests`, `IrFitTests` (`IrFitTests.KeyReads.cs`) | none | none | [decision 0254](docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md) |
| The compatibility level | `SqlProjectReaderTests`, `DeclaredLevelTests`, `LevelRefusalTests` | `CompatibilityLevelObservationTests`, `LevelDifferenceObservationTests` | | "What a compatibility level refuses", [decision 0200](docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md), [decision 0201](docs/decisions/0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md), [decision 0231](docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md) |
| The callers' session | `SessionTests` | `SessionObservationTests` | `tests/fixtures/meters` | "The callers' session" |
| Masked columns | `MaskingTests` | `MaskingObservationTests` | `tests/fixtures/fittings` | "Masked columns", [decision 0118](docs/decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md) |
| Precision lost | `PrecisionLossTests` | `PrecisionLossObservationTests`, `PrecisionLossGridTests` | `tests/fixtures/assays` | "Precision lost" |
| Binary values | `BinaryTests` | `BinaryObservationTests` | `tests/fixtures/gallery` | "Binary values", [decision 0081](docs/decisions/0081-binary-values-are-a-kind-of-their-own-counted-in-bytes.md) |
| XML values | `XmlTests`, `XmlExpressionTests`, `XmlSchemaTests` | `XmlObservationTests`, `XmlExpressionObservationTests`, `XmlSchemaObservationTests` | `tests/fixtures/loom` | "XML values", [decision 0133](docs/decisions/0133-an-xml-value-is-a-kind-of-its-own-a-branded-string.md), [decision 0137](docs/decisions/0137-xml-s-nodes-query-for-xml-and-openxml-are-typed-as-the-server-gives-them.md), [decision 0139](docs/decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md) |
| Vectors | `VectorTests`, `VectorFromJsonTests`, `ParameterTests.JsonColumns.cs` | `VectorObservationTests`, `VectorParameterObservationTests`, `TableTypeJsonObservationTests` | | "Vectors", "Table-valued parameters", [decision 0184](docs/decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md), [decision 0188](docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md), [decision 0196](docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md), [decision 0231](docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md) |
| Graph tables | `GraphIdTests` | `GraphTableObservationTests` | `tests/fixtures/routes` | "Graph tables" and "Shortest paths", [decision 0186](docs/decisions/0186-a-graph-id-is-json-text-holding-its-object.md), [decision 0191](docs/decisions/0191-a-shortest-path-s-aggregate-is-the-ordinary-aggregate-over-at-least-one-step.md), [binding](docs/internals/03-binding.md) |
| Canonical value sets | `CanonicalValueSetTests` | `CanonicalValueSetObservationTests`, `CollationFoldGridTests` | `tests/fixtures/tannery` | [decision 0043](docs/decisions/0043-a-value-set-is-canonical-by-a-fold-observed-from-the-server.md) |
| A literal's own value set, and sets converted through expressions | `LiteralValueSetTests` | `LiteralValueSetObservationTests` | `tests/fixtures/bazaar` | "Closed value sets through expressions", [decision 0229](docs/decisions/0229-a-literal-is-its-own-value-and-an-operand-s-set-is-converted-with-it.md) |
| Whether a fixed-length value has its full length | `ExactLengthTests` | `ExactLengthObservationTests` | `tests/fixtures/gallery` | "Closed value sets through expressions", [decision 0285](docs/decisions/0285-an-exact-length-is-a-fact-of-the-value.md) |
| A value set on a fixed-length column under a binary collation | `FixedLengthSetTests` | `CheckConstraintObservationTests` | `tests/fixtures/checks` | "Closed value sets through expressions", [decision 0273](docs/decisions/0273-a-generated-check-holds-every-fact-the-ir-has.md) |
| A name that a script gives to another object | `ReplacedNamesTests` | `VariableNameObservationTests` | none | [decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md) |
| `GO` with a count or a `;` | `BatchCountTests`, `JoinedBatchTests` | `RepeatedBatchObservationTests`, `JoinedBatchObservationTests` | none | [decision 0259](docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md) |
| A key that a script adds to a table | `SkippedKeyTests` | `SkippedKeyObservationTests`, `GuardedCommitObservationTests` | none | [decision 0217](docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md) |
| A definition in a transaction that may not be committed | `UncommittedDefinitionTests` | `UncommittedDefinitionObservationTests` | none | [decision 0264](docs/decisions/0264-a-definition-counts-only-where-it-is-surely-committed.md) |
| SQLCMD variables | `SqlcmdVariableTests`, `VariableNamesTests`, `StringsWithVariablesTests` | `SqlcmdVariableObservationTests`, `VariableNameObservationTests`, `StringWithVariableObservationTests` | `tests/fixtures/kiosk` | [decision 0046](docs/decisions/0046-a-sqlcmd-variable-in-a-body-is-unknown.md) |
| Result columns without a name | `UnnamedColumnTests` | `UnnamedColumnObservationTests`, with the driver's in `MssqlDriverObservationTests` (`MssqlDriverObservationTests.UnnamedColumns.cs`) | `tests/fixtures/tallies` | "A select list's names", [decision 0159](docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md) |
| Columns SQL Server can't find | `ColumnNotFoundTests` | `BindingObservationTests` (`BindingObservationTests.ColumnsNotFound.cs`, `BindingObservationTests.ColumnsNotFoundInTriggers.cs`, `BindingObservationTests.Properties.cs`), `UnreadAssignmentObservationTests`, `QueryFileRefusalObservationTests` | none | "Columns SQL Server can't find", [decision 0230](docs/decisions/0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md), [decision 0260](docs/decisions/0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md) |
| `SELECT *` | `SelectStarTests` | `SelectStarObservationTests` | `tests/fixtures/haberdashery` | "`SELECT *`", [decision 0047](docs/decisions/0047-a-star-is-bound-against-the-tables-the-project-defines.md) |
| Parameters | `ParameterTests` | `ParameterObservationTests` | `tests/fixtures/till` | "Parameters" |
| Parameters of a procedure a script changes | `ChangedParameterTests` | `ChangedParameterObservationTests` | none | "Parameters", [decision 0261](docs/decisions/0261-a-changed-procedure-s-parameters-have-no-type.md) |
| Descriptions | `DescriptionTests`, with `DescriptionFinderTests` and `ExtendedPropertyCallsTests` in `tests/Haruspex.Tests/Sources` | `DescriptionObservationTests` | `tests/fixtures/lectern` | "Descriptions", [decision 0128](docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md) |
| Binding | `BinderTests`, in `tests/Haruspex.Tests/Semantics` | `BindingObservationTests`, `NameComparisonObservationTests`, `NameCharacterObservationTests` | `tests/fixtures/scopes` | the Semantics README's "How data flows through it" |
| The collation names are compared by | `NameComparisonTests`, `NameMapTests`, `OtherSpellingTests`, `MeetingNamesTests`, `OwnJsonTypeTests`, `SchemaElementTests`, `ConstructTests` (`ConstructTests.Collations.cs`) | `NameCollationObservationTests`, `NameClaimObservationTests`, `RefusedNameObservationTests` | none | [decision 0220](docs/decisions/0220-names-are-compared-as-the-collation-compares-them.md), [decision 0248](docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md), [decision 0265](docs/decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md) |
| Names the server keeps for itself | `ServerNameTests` | `ServerNameObservationTests` | none | [decision 0290](docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md) |
| Names a body may change | `NameChangeTests`, `QueryFileChangeTests` | `BindingObservationTests` (`BindingObservationTests.NameChanges.cs`) | none | "Flow statements", [binding](docs/internals/03-binding.md) |
| Objects a statement renames or moves | `RenamedObjectTests`, and `ObjectNameTextTests` in `tests/Haruspex.Tests/Sources` | `RenamedObjectObservationTests` | none | [binding](docs/internals/03-binding.md) |
| The graph of objects | `ObjectGraphTests`, `UnwrittenEdgeTests`, `StringEdgeTests`, `ScriptEdgeTests`, `OtherModulesTests`, `PackageDependencyTests` and `GraphAgreementTests`, in `tests/Haruspex.Tests/Graph` | `GraphObservationTests` and `GraphStringObservationTests` | every fixture | the graph's [README](src/Haruspex.SqlServer.Graph/README.md), [decision 0279](docs/decisions/0279-the-graph-is-a-document-and-a-builder.md) |
| Query files | `QueryFileTests` | `QueryParameterObservationTests`, `QueryTextObservationTests`, `QueryFileSeparatorObservationTests` | the invented shop in `InferQuery.Shop` (`tests/Shared`) | "Query files", [decision 0059](docs/decisions/0059-a-query-file-s-parameters-are-typed-from-their-uses.md) |

Twenty-one classes are named otherwise, for what they cover across families: `ConstructTests` (queries, results and sources
in general, with `FOR JSON`'s rules in `ForJsonObservationTests` and `tests/fixtures/orders`), `FactFlowTests` (facts a
value carries through expressions), `ValueEqualityTests` (the laws equality of values and shapes keeps, over a generated
sample), `LatticeLawTests` (the laws of each fact's lattice and of the join of values, over a generated sample),
`ProducedListTests` (the results the paths of a body return, kept as a list and as a set), `SharedReadingTests` (a table-valued function read
once for several calls, held to a reading made for each), `SetOperationGrowthTests` (the memory a list of set operations asks for, which grows
with its length), `FixedPointTests`
(the one iteration every solver uses), `SettledWarningTests` (which of its passes gives warnings), `FactsTests` (the one environment of what filters and branches prove),
`CatalogueSweepTests` (every built-in type through every operator, with `CatalogueSweepGridTests` checking each type against
the server), `OpaqueSweepTests` (a value of no type haruspex models through everything that takes one, with `OpaqueSweepGridTests`
running each claim on the server), `TypePairTests` (every type beside every other, in each construct that gives its values one type), `ConversionsTests` (the table of conversions as
data, each row observed in `ConversionObservationTests`), `FunctionTableTests` (the table of built-in functions as data: a row
for each function of the catalogue, each observed), `GuaranteeObservationTests` (what the README's assumptions and known gaps
say SQL Server does), `SeveralObjectsTests`, `SeveralObjectsLocalTableTests`, `HeldRowsTests` and `SeveralObjectsNamedKeyTests` (the warning for
`WITHOUT_ARRAY_WRAPPER` over several rows, over a body's own table filled once, and over a name filtered by its key, observed in
`SeveralObjectsObservationTests`) and, in Semantics, `BuiltInTypeObservationTests` (the
catalogue of built-in types, row by row, against the server) and `SchemaFactsTests` (what types, alias types and CHECK constraints
guarantee, observed in `CheckConstraintObservationTests` on `tests/fixtures/checks`). `OPENJSON` belongs to two families: as
a source of rows with its `WITH` columns (`SetJoinTests.OpenJson.cs`), and reading JSON a procedure built and traced
(`JsonTracingTests.OpenJsonAndJsonValue.cs`). One observation class observes a driver rather than the engine:
`MssqlDriverObservationTests`, what the mssql driver hands an application for each form of JSON, which
`MssqlDriverAcceptanceTests` parses with the generated schemas
([decision 0048](docs/decisions/0048-an-absent-json-result-reads-as-null.md)). `CodeReferenceTests` checks that every name in these tables exists, and
`ConstructFamilyTests` that every Inference test class and every observation or grid class is named here.

## Renaming or removing a name users write

**Never rename or remove a name a user writes or a tool reads without the table of deprecations**
([`Deprecations.Shipped`](src/Haruspex.Config/Deprecations.cs)): a key or a value of the config file, a command, an option or
one of its aliases, an environment variable. An entry keeps the old name working, with a warning (HAR3026 or HAR6047) that names
the new name and the version that removes the old one, until that version; then the old name and its entry go together. A
renamed key also gets its old name in `schemas/haruspex.schema.json`, a copy of the new key's marked `"deprecated": true`, with
the two refused together: `"dependentSchemas": { "<old>": { "properties": { "<new>": false } } }`. A renamed value is still
taken: the value's schema becomes `"anyOf": [<what it was>, { "const": "<old>", "deprecated": true }]`. Exit codes and diagnostic codes are never renamed.

`PublicSurfaceTests` keeps every such name in a committed snapshot, so a rename or a removal shows in review, and fails when a
name the last release had leaves it or changes its meaning except through the table. `DeprecationTableTests` holds the table to the schema, `--help`
and the two codes' pages, and fails when a name reaches its removal version. A name no release has carried still changes freely.
The rule and why are [decision 0171](docs/decisions/0171-a-name-is-deprecated-before-it-is-removed.md).

## Layers

The code is split into layers, one project each, and **a layer refers only to the layers and packages its row
in the table allows**: only `Sources` reads a database project, `Semantics` never sees the IR, the IR and the
emitters never see SQL, and no SQL Server layer knows the emitters. The table, the reasons for its
lines, and the types that were split to fit it are in [docs/architecture.md](docs/architecture.md).

`tests/Haruspex.Tests/Architecture/ArchitectureTests.cs` enforces it: it reads the table in `docs/architecture.md`, which is its only
copy, and each assembly's references and each project file's, failing on anything the table doesn't allow. A new layer,
or a new reference between layers, is a change to that table's row, nowhere else. Never weaken the test to let a
reference through; move the code to the layer that may know it.

**Each file holds one type and is named after it** (`Table.cs` holds `Table`), so a type's name says where it is.
Nested types stay in the type they belong to, and a partial type's parts are named after the type and the part
(`Typer.Case.cs`).
`tests/Haruspex.Tests/Architecture/SourceLayoutTests.cs` enforces it.

| Path | What it holds |
|---|---|
| `src/Haruspex.*` | The layers, one project each. What each knows and may refer to is in [the table in docs/architecture.md](docs/architecture.md#the-table); each project's `README.md` describes it. |
| `schemas` | The published JSON Schemas: of `haruspex.json`, checked against examples by `ConfigSchemaTests`; and of the IR's file, one per IR version in `schemas/ir`, the current one generated from the model by `IrJsonSchema` and never edited by hand (`IrJsonSchemaTests` fails when it is stale; rewrite it with `HARUSPEX_ACCEPT=1`), and older ones kept as they were ([its README](schemas/ir/README.md)). |
| `tests/Haruspex.Tests` | Unit, snapshot, end-to-end and architecture tests, a folder per layer ("Where a construct's tests are", above). |
| `tests/Haruspex.DifferentialTests` | Runs the fixtures in SQL Server and checks the output against the IR and the generated Zod. |
| `tests/Shared` | Test support compiled into both test projects (`Haruspex.TestSupport`): the fixtures, found by listing their folder (`Fixture`); inferring procedures from SQL a test writes (`InferProcedure`) and finding things in the IR (`IrNavigation`); temporary folders, the repository's paths, and running the emit-check npm package. |
| `tests/fixtures` | The fixtures, one folder each: schema, seed, runs and expected outputs ([its README](tests/fixtures/README.md)). |
| `tests/dacpacs` | DACPACs built from the fixtures, the corpus and two small projects, and a few built or extracted in other ways, each with how it was made ([its README](tests/dacpacs/README.md)). DacFx made them, in development only; nothing refers to it. |
| `tests/ir-versions` | One IR file from each version of the format, which the reader must read or refuse ([its README](tests/ir-versions/README.md)). |
| `tests/emit-check` | A small npm package that type-checks the generated Zod. |
| `tests/emit-lint` | A small npm package that lints the generated Zod. |
| `examples` | Small applications that use what haruspex generates, compiled by the tests and in CI ([greenhouse](examples/greenhouse/README.md)). |
| `tests/prose` | The prose checks (`check.sh`), their npm package and the fixtures that test them. |
| `packaging/npm` | The npm packages: the launcher of the `haruspex` command, and the script that packs it and each platform's binary into tarballs ([its README](packaging/npm/README.md)). |
| `site` | The script that builds haruspex.tools, which serves every address haruspex writes, and its tests ([its README](site/README.md)). |

Only `Model`, `Syntax` and `Sources` are packable (`IsPackable`, with package metadata and a readme), with `Diagnostics`
and `Collections` because their types are in those layers' public API; every other project is not. Nothing is published
yet: that is a later decision, so don't push packages anywhere. Their public API must be documented, which the build
enforces: a public member without a comment is an error (`CS1591`) in all five and in the layers reusable enough to follow
them (`Semantics` and `Ir`), and `PackableDocumentationTests` fails on a packable project that `.editorconfig` leaves out.
A comment says what the member is for, not its name again.

## Dependencies

Every dependency is listed here with its licence and the reason it is needed. A new one needs the same, and
the maintainer's agreement.

| Package | Licence | Used by | Why |
|---|---|---|---|
| `Microsoft.SqlServer.TransactSql.ScriptDom` | MIT | Model, Sources, Semantics, Inference | Microsoft's own T-SQL parser: the only way to read T-SQL as SQL Server does. |
| `System.CommandLine` | MIT | CLI | Argument parsing, help and usage errors, maintained by the .NET team. |
| `YamlDotNet` | MIT | Yaml | The YAML parser, for a service's OpenAPI document written in YAML; only its parser's events, never its object mapping, which reflects ([decision 0156](docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)). |
| `Corvus.Text.Json`, `Corvus.Text.Json.Validator` | Apache-2.0 | Schemas | Checks each file haruspex writes against its JSON Schema before it is written ([decision 0164](docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md)): the whole of draft 2020-12, compiled at run time with no code generated, so the Native AOT binary checks as the tests do. Version 5, not the version 4 `Corvus.Json.*` packages, whose validator brings Roslyn. It brings `Corvus.Regex.Ecma262` (Apache-2.0), which matches a `pattern` as ECMAScript does, and `NodaTime` (Apache-2.0), for the date and time formats; all four ship in the binary, with their licences in `packaging/licenses`. Corvus.Text.Json also holds data from the Unicode Character Database, under the Unicode License V3, given in its notices there. |
| `Microsoft.CodeAnalysis.CSharp` | MIT | the analysers in `analysers/`, their tests | The compiler's API, which haruspex's own build-time check of switches over closed hierarchies is written against ([decision 0032](docs/decisions/0032-a-switch-over-a-closed-hierarchy-is-exhaustive.md)). Build time only: nothing ships it. |
| `xunit.v3` | Apache-2.0 | tests | The test framework; runs on Microsoft.Testing.Platform (opted into in `global.json`). |
| `typescript` (npm) | Apache-2.0 | emit-check, examples | Compiles the generated Zod, to prove it type-checks. |
| `zod` (npm) | MIT | emit-check, examples | The library the generated code targets, pinned so the check is repeatable. |
| `ajv`, `ajv-formats` (npm) | MIT | emit-check | Validates real output against the generated JSON Schema, and each generated document against the draft 2020-12 meta-schema, as the differential acceptance test of the second emitter; `ajv-formats` asserts `format`, which draft 2020-12 leaves an annotation. The most used JSON Schema validator, in the package the Zod acceptance test already runs in. |
| `mssql` (npm) | MIT | emit-check, examples | The SQL Server driver most Node applications call procedures through: the differential tests observe what it hands over, parse that with the generated schemas, and call every fixture's procedures through the generated functions over it, and the example application calls it. |
| `@types/mssql` (npm) | MIT | emit-check, examples | `mssql`'s type declarations, which it doesn't ship, so that the generated functions and the example application compile against the driver. |
| `eslint`, `@eslint/js` (npm) | MIT | emit-lint | Lints the generated Zod with ESLint's recommended rules, as a team that lints its own code would. |
| `typescript-eslint` (npm) | MIT | emit-lint | The strict and stylistic rules for TypeScript, and the parser ESLint needs to read it. |
| `typescript` 6 (npm) | Apache-2.0 | emit-lint | typescript-eslint's parser, which needs the compiler's JavaScript API (below 6.1). |
| `cspell` (npm) | MIT | prose check | Spelling in British English across Markdown, C# and the workflows, identifiers included. |
| `mermaid` (npm) | MIT | prose check | Mermaid's own parser, to prove every diagram in the Markdown parses. |
| `jsdom` (npm) | MIT | prose check | The DOM that Mermaid's parser needs in Node for some diagram types, instead of a browser. |
| Vale (Docker image `jdkato/vale`) | MIT | prose check | Checks the house style's rules in the Markdown and the C# comments. |
| `Microsoft.Data.SqlClient` | MIT | differential tests | Microsoft's SQL Server driver for .NET: the tests must run procedures and read their results as SQL Server returns them. |
| `Testcontainers.MsSql` | MIT | differential tests | Starts a throwaway SQL Server in Docker when no server is configured, as in CI, of either version the tests run on. |
| `System.Security.Cryptography.Pkcs` | MIT | differential tests | Not used directly: pinned to a patched version because the one SqlClient brings has two advisories (see `Directory.Packages.props`). |
| `Microsoft.SqlServer.Dacpacs.Master` | Microsoft Software License Terms | tests | Microsoft's `master.dacpac`, to show the hand-written stand-in in `tests/dacpacs/master-shape` has its shape. Its terms allow use "to develop and test your applications" and not redistribution, so it is only restored, never committed or copied. |

These three are used only by the differential tests, and nothing in them is shipped. Their transitive
packages are MIT, with one exception: `Microsoft.Data.SqlClient.SNI.runtime`, SqlClient's native network
layer for Windows, is under the Microsoft Software License Terms. They allow it to be used freely "to develop
and test your applications", which is all the tests do; like DacFx's, they ask anyone who *redistributes* it to
indemnify Microsoft. So it must never reach anything haruspex ships: the shipped projects under `src/` must
not reference SqlClient.

`mssql` and `@types/mssql` are development dependencies of the emit check and the example, and nothing in them is shipped; the
generated functions import `mssql`, which an application that uses them installs itself.
The 75 npm packages `mssql` brings (76 with its types) are MIT, BSD-3-Clause, ISC or 0BSD; most are tedious's support for
signing in with Microsoft Entra ID (`@azure/identity` and its libraries), which the tests never use.

`ajv` and `ajv-formats` are development dependencies of the emit check too, and nothing in them is shipped. They bring four
packages: `fast-deep-equal`, `json-schema-traverse` and `require-from-string`, under the MIT licence, and `fast-uri`, under
BSD-3-Clause.

The prose check's packages run only in development and CI, and nothing in them is shipped. Most of the 259 npm
packages they bring are MIT, ISC, BSD or Apache-2.0; the others are permissive too (MIT-0, CC0, Unlicense,
BlueOak, WTFPL, MPL-2.0 or Apache-2.0 for DOMPurify), except two that are not ordinary code licences: cspell's
dictionary of common misspellings is CC BY-SA 4.0, and `elkjs`, a layout engine Mermaid includes but the check
never calls, is EPL-2.0. Both would matter only to someone redistributing them, which this repository does not.

The corpora are data, not dependencies. The fetched ones are never in the repository: each is under its own licence, named
in `tests/corpus/fetched.json`, and only counts made from it and the manifest's file paths are committed, with a name in a lowered floor's reason. Every file in the repository that isn't
haruspex's own is in this list, with its licence beside it and a record of where it came from. A new one is added to the list
with both.

| Where | What | Licence | Where it came from |
|---|---|---|---|
| `tests/corpus/sql-server-samples` | Two of Microsoft's sample databases, the vendored corpora | MIT, `license.txt` beside them | `tests/corpus/manifest.json`: the commit and each file's hash ([its README](tests/corpus/README.md)) |
| `tests/fixtures/adventure-works`, `tests/fixtures/wide-world-importers` | A few tables of those samples, which the fixtures deploy | MIT, `license.txt` in each | each table's script names the sample's file and what was left out |
| `tests/dacpacs/corpus` | Two DACPACs built from WideWorldImporters, which hold its scripts | MIT, `license.txt` beside them | `build.sh corpus` and `build.sh ssdt` ([its README](tests/dacpacs/README.md)) |
| `tests/sarif` | The SARIF 2.1.0 schema the SARIF output is tested against | MIT, `LICENSE` beside it | [its README](tests/sarif/README.md): the commit, the path and the hash |
| `packaging/licenses` | The licence texts of the libraries the binary ships | each its own | [its README](packaging/licenses/README.md): the commit of each |

Nothing builds or ships any of them, except the licence texts, which go with the binary.

ScriptDom (MIT) is the only SQL dependency. **DacFx must not be added**: its licence requires anyone who
redistributes it to indemnify Microsoft. The packages haruspex ships carry the libraries it uses, so they would redistribute it, and its
maintainer doesn't take that on for a free tool. DACPACs will
be read directly from their `model.xml`. Snapshot tests use a small helper in the repository rather than a
snapshot library; `tests/Haruspex.Tests/Snapshotting/README.md` says why.

## Review of agent and CI configuration

`.github/CODEOWNERS` names the maintainer as the owner of `.claude/`, `.github/`, `AGENTS.md` and `CLAUDE.md`, so GitHub
asks for the maintainer's review on a pull request that changes them. It asks; no setting requires it yet, so the review is
the maintainer's rule rather than GitHub's. Agent instructions and hooks run on contributors' machines, and workflows run in CI with
the repository's permissions, so a change to them is a change to what runs on other people's computers.

## Licence

By contributing you agree that your contribution is licensed under the [Apache License 2.0](LICENSE).
