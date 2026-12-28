# IR files, one per version

One IR file from each version of the format, kept so that the reader is tested against what each version really wrote. The
files of the versions the reader reads, 0.46 to 0.49, must be read, and round trip to the same bytes; every other must be
refused, naming its version and the versions the reader reads, and saying to write the file again from its source
(`IrVersionTests`). 0.46 is the format reset before haruspex's first release, so the files of 0.1 to 0.45 are kept as history
that the reader refuses ([decision 0162](../../docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md)); 0.47 labels only
a document in which a side says `optional` ([decision 0166](../../docs/decisions/0166-a-side-may-say-optional.md)), and 0.48 only
one that holds the definition of an `xml` schema collection or a CLR type
([decision 0170](../../docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md)), and 0.49
only one in which a parameter's JSON is inferred or says why it isn't
([decision 0181](../../docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)), a number is whole
([decision 0190](../../docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md)) or has a step
([decision 0194](../../docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md)), a table type's column is JSON text
([decision 0196](../../docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md)), a value may
be null for a key it can't use
([decision 0193](../../docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md)), an unknown's
SQL is refused ([decision 0247](../../docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md)), a source's
compatibility level is declared
([decision 0200](../../docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md)), or something is assumed of it
([decision 0245](../../docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md)). The reader
refuses rather than migrates; the guide's chapter [The IR as a contract](../../docs/internals/10-the-ir-as-a-contract.md) says
why.

Each file is named for its version (`0.15.ir.json`) and holds the IR of the invented procedure `sales.get_order` from the
`orders` fixture, exactly as haruspex wrote it at the commit that set that version, but where the table says otherwise:

| Version | Commit |
|---|---|
| 0.1 | `fe273c8` |
| 0.2 | `97eb734` |
| 0.3 | `aec154a` |
| 0.4 | `f3d3c15` |
| 0.5 | `7bfb0c3` |
| 0.6 | `12ab442` |
| 0.7 | `506ebaa` |
| 0.8 | `871a395` |
| 0.9 | `5de5c7b` |
| 0.10 | `d2c4056` |
| 0.11 | `5501688` |
| 0.12 | `c47163a` |
| 0.13 | `f98e9c4` |
| 0.14 | `3bdcf35` |
| 0.15 | `89756aa` |
| 0.16 | `8a7c00d` |
| 0.17 | `4e7760b` |
| 0.18 | `e5bf149` |
| 0.19 | `06fae1b` |
| 0.20 | `d89c6f1` |
| 0.21 | `d6be159` |
| 0.22 | `f63964c` (set at `6aff87d`; `returnsCode` added at `f63964c`, before 0.22 reached `main`) |
| 0.23 | `5bfdbcbd` |
| 0.24 | `c4093e7d`; a document of one database is still written as 0.23, so this file is `sales.get_order` combined with a baseline in which it didn't return `isPriority` |
| 0.25 | `7bf29fb6`: each field says the columns it is read from (`from`) |
| 0.26 | `a98bd37d` (first set at `645af81a` as 0.25, and numbered 0.26 when merged with the commit that took 0.25); a document that defines none is still written as before, so this file is `till.add_lines` from the `till` fixture, whose `@lines` is a table-valued parameter |
| 0.27 | `61796266`; a document that holds none is still written as before, so this file is `gallery.get_image` from the `gallery` fixture, whose columns are `varbinary`, `binary`, `rowversion` and `varbinary(max)` |
| 0.28 | `6316017d`; a document that declares none is still written as before, so this file is `parcels.get_parcel` from the `parcels` fixture, whose three columns are declared |
| 0.29 | `a31e0f12`; a document in which no reason says what makes it so is still written as before, so this file is `parcels.parcel_paths` from the `parcels` fixture, whose paths into the declared columns may find nothing |
| 0.30 | `bab09d28`; every document is 0.30, so this file is `sales.get_order` again, written by `haruspex generate database --include sales.get_order` in the `orders` fixture with the build of `75164c64`, which its `source.writtenBy` names (one written before its commit was made would name the commit it was made on) |
| 0.31 | `5e684c55`; a document that declares no build is still written as 0.30, so this file is `sales.get_order` read from the package `tests/dacpacs/versions/orders-extract.dacpac` with the config file's `"builds": ["orders-extract.dacpac"]`, written by `haruspex generate` with the build of that change before it was committed, so its `source.writtenBy` names `be03b34a`, the commit it was made on |
| 0.32 | `4114a3b7`; a document read from one folder is still written as before, so this file is `sales.get_order` read from the `orders` fixture's `database/tables` and `database/procedures` as two folders, written by `haruspex generate database/tables database/procedures --include sales.get_order` with the build of that change before it was committed, so its `source.writtenBy` names `a45b32f9`, the commit it was made on |
| 0.33 | `2bd6ac0c`; a document that records no description is still written as before, so this file is `sales.get_order` read from a copy of the `orders` fixture's `database` with one more script, which sets three descriptions (`sales.get_order`'s, its `@order_id`'s and the column `sales.order.reference`'s) by `sp_addextendedproperty`, written by `haruspex generate database --include sales.get_order` with the build of that change before it was committed, so its `source.writtenBy` names `9b5b678b`, the commit it was made on |
| 0.34 | the commit that set it; a document that holds no XML value is still written as before, so this file is `loom.get_pattern`, whose `draft` and `notes` are `xml` columns, written by `haruspex generate database --include loom.get_pattern` in the `loom` fixture with the build of that change before it was committed, so its `source.writtenBy` names `215a5bd3`, the commit it was made on |
| 0.35 | the commit that set it; a document that holds no fact of an XML schema collection is still written as before, so this file is `loom.frame_shafts`, read from a copy of the `loom` fixture's `database` with two more scripts, a collection `loom.frame_schema` whose `frame` requires a `shafts` of `xs:int` from 2 to 32 with a table `loom.frame` typed by it, and the procedure reading `shafts` by `value()`, written by `haruspex generate database --include loom.frame_shafts` with the build of that change before it was committed, so its `source.writtenBy` names `0e0e5b89`, the commit it was made on |
| 0.36 | the commit that set it; a document that declares no endpoint is still written as before, so this file is `billing.get_plan` from the `tariffs` fixture, which calls the wrapper `billing.call_api` with a path that matches a declared endpoint, written by `haruspex generate --include billing.get_plan` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `54172aab`, the commit it was made on |
| 0.37 | the commit that set it; a document that declares no parameter is still written as before, so this file is `parcels.quote_options` from the `parcels` fixture, whose `@options` is declared in its script, written by `haruspex generate --include parcels.quote_options` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `f8c3d6a2`, the commit it was made on |
| 0.38 | the commit that set it; a document that holds no value of the session's state is still written as before, so this file is `gate.admit` from the package `tests/dacpacs/turnstile/turnstile.dacpac`, whose `SCOPE_IDENTITY()` is `session-state`, written by `haruspex generate turnstile.dacpac --include gate.admit` with the build of that change before it was committed, so its `source.writtenBy` names `8daa1172`, the commit it was made on |
| 0.39 | the commit that set it; a document that holds no value the server may compute again is still written as before, so this file is `meter.live_readings`, read from a copy of the `meters` fixture's `database` with two more scripts, a CLR scalar function `meter.next_reading` and the procedure filtering a derived table's column it computes, written by `haruspex generate database --include meter.live_readings` with the build of that change before it was committed, so its `source.writtenBy` names `21981892`, the commit it was made on |
| 0.40 | the commit that set it; a document that declares no CLR function's JSON is still written as before, so this file is `shop.plans` from the `relays` fixture, whose `rest.get_plan` is declared under `functions`, written by `haruspex generate --include shop.plans` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `571accfe`, the commit it was made on |
| 0.41 | the commit that set it; a document that holds no fact a filter proves is still written as before, so this file is `rink.overlaps` from the `sets` fixture, whose third result's `member_id` is filtered to 1 and to 2, written by `haruspex generate database --include rink.overlaps` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `f10df573`, the commit it was made on |
| 0.42 | the commit that set it; a document that records no operation of a service's OpenAPI document is still written as before, so this file is `billing.get_plan_v2` from the `tariffs` fixture, an operation of its `openapi/billing.json`, written by `haruspex generate database --include billing.get_plan_v2` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `33995e35`, the commit it was made on |
| 0.43 | the commit that set it; a document that says nothing of a NULL argument is still written as before, so this file is `wicket.scan` from the `wicket` fixture, whose `@code` a guard refuses NULL and whose `@holder` is tested for NULL by a message only, written by `haruspex generate database --include wicket.scan` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `b792617b`, the commit it was made on |
| 0.44 | the commit that set it; a document that holds no result column without a name is still written as before, so this file is `tallies.sale_notes` from the `tallies` fixture, whose second column has no name, written by `haruspex generate database --include tallies.sale_notes` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `5c9773e5`, the commit it was made on (merged with `main` at `265c7760`, whose 0.43 it follows) |
| 0.45 | the commit that set it; a document that holds no refused parameter whose default is NULL is still written as before, so this file is `wicket.admit_at` from the `wicket` fixture, whose `@gate_id int = NULL` a guard refuses NULL, written by `haruspex generate database --include wicket.admit_at` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `b7af1d78`, the commit it was made on |
| 0.46 | the commit that set it; every document is 0.46, so this file is `wicket.admit_at` from the `wicket` fixture again, written by `haruspex generate database --include wicket.admit_at` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `33719b7f`, the commit it was made on. Where it differs from 0.45's file is the format's reset alone |
| 0.47 | the commit that set it; a document in which no side says `optional` is still written as 0.46, so this file is `billing.get_plan_v2` from the `tariffs` fixture combined with itself, whose body's plan type meets the problem type too, so `status`, which the problem's schema doesn't require, has a baseline side that says `optional`, written by `haruspex generate --include billing.get_plan_v2 --baseline database` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `11871a11`, the commit it was made on. Since [decision 0167](../../docs/decisions/0167-a-union-s-variants-pair-one-to-one.md) that command writes 0.46, as each type meets its own, so the file is kept as it was written, not written again |
| 0.48 | the commit that set it; a document that holds no definition of an `xml` schema collection or a CLR type is still written as before, so this file is `loom.check_drafts` from the `loom` fixture, whose `@card` is `xml(DOCUMENT dbo.card_schema)`, written by `haruspex generate database --include loom.check_drafts --out out` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `ed23e05f`, the commit it was made on |
| 0.49 | the commit that set it; a document in which no parameter's JSON is inferred is still written as before, so this file is `crate.place_lines` from the `crates` fixture, whose `@lines` is read by `OPENJSON … WITH`, written by `haruspex generate database --include crate.place_lines --out out` in a copy of the fixture with the build of that change before it was committed, so its `source.writtenBy` names `1941c2e0`, the commit it was made on |

**When the version changes**, add the new version's file here, written by the new version, and a row for it. The test fails
until there is one, so that every version the format has ever had is kept. After 0.46 a version is labelled by content, so the
reader goes on reading an older file whose every document means the same in the new version; the test reads each such file, and
refuses the rest.
