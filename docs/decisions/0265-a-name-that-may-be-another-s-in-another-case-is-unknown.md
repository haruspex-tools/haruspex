# A name that may be another's in another case is unknown

**Date:** 28 Dec 2026

**Decision.** Two names of one namespace may differ by more than case and still be one after a change of case. `cafe` and `Café` are such a pair where the
collation counts case and ignores accents: there `[Cafe]` is `Café`, not `cafe`. Where the source writes a name that is neither as created, but is one of
them in another case, haruspex trusts neither object. The reason names both, the place and the collation, and says to write each name exactly as it was created.

**Context.** Every lookup of an object or a column ignores case ([decision 0119](0119-names-that-differ-only-in-case-are-an-error.md)). It rested on SQL Server
refusing a name written in another case than its own where case counts. That is untrue of such a pair, as it is where an object the source doesn't show has the name written (decision 0119, "A known gap"). After `CREATE TABLE dbo.cafe (v int NOT NULL)` and
`CREATE TABLE dbo.[Café] (v varchar(5) NOT NULL)`, `SELECT v FROM dbo.[Cafe]` gives strings, and haruspex said `int`. `ALTER TABLE dbo.[Cafe]` changes the second,
and haruspex changed the first.

Observed on SQL Server 2025 (`NameClaimObservationTests`):

| Collation | Beside `cafe` and `Café` |
|---|---|
| Counts case, ignores accents | `[Cafe]` is `Café`, `café` is `cafe`, `CAFE` is neither |
| Counts both | Only the exact names are found. But `[Strasse]` is `Straße` beside `strasse` |
| Ignores case | Every name in another case is still its own |
| Turkish, either way of counting case | `ID` is `ıd`, not `id`, where case is ignored |

It holds of tables, views, procedures, functions, types, schemas, synonyms, sequences, triggers, keys, checks, the column list of an `INSERT` and the parameter that an
`EXEC` names. In the Hungarian collations tried, `ccs` and `cscs` are one name in any case, so the second object is refused.

**How it is found.** Reading first looks for pairs in each namespace (`NameComparison.Meeting`). Only where there is one does it search the source for a third
spelling (`Spellings`): the statements, the strings in them and a package's elements, but not comments.

- The collation the project states decides whether two names are a pair. Where it states none, any two that meet under some collation are.
- Under a collation that ignores case there is never a pair, except in those that compare by more than case, as the Turkish ones do.
- A pair may hold an object that the source declares nowhere, but that a statement makes: under a condition, in a string that is run, by `SELECT … INTO` or in a body
  (`SchemaDeclarations.NamesMade`). `CREATE TABLE dbo.cafe` beside `EXEC('CREATE TABLE dbo.[Café] …')` is such a pair. A name built at run time isn't followed, as elsewhere.
- A table or a view that a `CREATE SCHEMA` makes in its own statement is in that schema, so `CREATE SCHEMA [Café] CREATE TABLE t (…)` makes `[Café].t` (`ServerReading`).
- The search doesn't ask what the third spelling names. A column called `[Cafe]` in another table costs both objects their types too. That is
  coarse, and such names are rare.
- A name of another database, or one that only the reading query writes, is asked for each time it is looked up (`DatabaseModel.Replaced`).
- For two columns or two parameters, the table or the module that holds them is unknown.
- A write to an object left unknown may fire any trigger, so what it returns is unknown.

**Variables and temporary tables** follow the server's collation, which no source records. A body that declares or creates two such names, and writes a third
spelling, is unknown (`SharedSpelling`). So is one that makes a table with two such columns.

A body with one `@café`, which it reads as `@Cafe`, has no such pair, and there is no wrong object to take. The server finds that variable, or refuses the module (137). There haruspex
reads the two as two spellings that may be one, and the body is unknown, as
[decision 0248](0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md) decided. `@café` read as `@CAFÉ` differs only in case and is read as that variable.

**Not covered.** The permissions of a pair weren't observed, and no claim rests on one.

**Alternatives.**

- *Compare every name as the collation does, at each lookup.* `[Cafe]` would then have `Café`'s type where the collation is stated. But every dictionary and
  every search by name would take a collation, for names that no public project we read has. Writing the name exactly gives the type back.
- *Make such a pair an error, as decision 0119 does for case.* SQL Server creates both, and a project that writes each name exactly is read rightly.

**In the code:** `NameComparison.MayMeet`, `NameComparison.Meeting`, `Spellings`, `Respelling`, `SchemaDeclarations.Doubted`, `DatabaseModel.Replaced`, `SharedSpelling`; tests in
`MeetingNamesTests` and `NameClaimObservationTests`.
