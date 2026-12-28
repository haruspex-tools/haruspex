# A name is claimed only where each catalog collation agrees

**Date:** 24 Dec 2026

**Decision.** A database's names are compared by its catalog's collation, which `CATALOG_COLLATION` may set apart from the
database's own. Where the source or the config file (`catalogCollation`) says which it is, that one decides. Where neither says, one
name is taken for another only where the database's collation and `SQL_Latin1_General_CP1_CI_AS` both do. The setting is absent by
default.

**Context.** [Decision 0220](0220-names-are-compared-as-the-collation-compares-them.md) compared a database's names by its own
collation. SQL Server compares them by the catalog's (observed on SQL Server 2025:
`NameCollationObservationTests`). A database made with `CREATE DATABASE … WITH CATALOG_COLLATION = SQL_Latin1_General_CP1_CI_AS`
has that one for its names, whatever collation its columns take, and a contained database compares its names by
`Latin1_General_100_CI_AS_KS_WS_SC`. So under a database's `Latin1_General_100_CS_AS`, a column written `V` was read as the outer
query's `V`, never NULL, where the server read the inner `v`, which was NULL.

A source seldom says which it is (observed with `Microsoft.Build.Sql` 1.0.0 and 2.3.0, and DacFx 170.5.96):

- A folder of scripts records nothing.
- A project for a version of SQL Server may set `CatalogCollation`, but its build drops it, and the database published from the
  package has its own collation for its names.
- A package extracted from a database whose catalog has a collation of its own doesn't record it. So a package that says nothing
  may be of either kind.
- A package for Azure SQL Database records the option where its project sets one. A package of a contained database says that it is
  contained.

**What follows from it.**

- `NameComparison.Of` makes the comparison, and `NameComparison.Either` stands for two of which one holds: what both say, and not
  settled where they differ.
- It costs little. The two differ only where a name is written in another case under a collation that tells case apart, or without
  its accent under one that ignores accents. A name written as it is declared is settled under both.
- A contained database needs no setting of its own. It can't be given a `CATALOG_COLLATION` (error 12845), so its collation is the
  setting's third value. Where nothing says a database is contained, no pair is settled that its collation would settle otherwise.
- A comparison says which mistake is safe. What rests a claim on two names being one asks `NameComparison.Is`. What takes a claim
  away asks `NameComparison.May`, which is true of a pair not settled too.
- A statement that disables, drops, masks, alters or renames may write another name than the object's (`[café]` for `cafe` where
  accents are ignored). It counts for every object it may be about (`ObjectsMeant`), unless the name it writes is itself an object's,
  since two objects of one name don't deploy. `WITH CHECK CHECK CONSTRAINT`, which gives a claim back, counts only where it surely
  names the constraint. So the collations are passed to the reader, which settles what each statement changes.
- Two such objects do deploy where the first is dropped in between: `CREATE PROCEDURE dbo.cafe`, `DROP PROCEDURE dbo.[café]`,
  `CREATE PROCEDURE dbo.[café]`. `EXEC dbo.cafe` then runs the second (observed: `NameClaimObservationTests`). So where a statement
  may take an object's name away and another may make it again, and either writes another spelling, neither definition is trusted
  (`Replacements`). The order of the statements isn't followed. So `init` takes a script that only drops or renames as one of the
  database's (`QueryOnlyScripts`): left out, its drop would go unseen.
- Variables, temporary tables, cursors and labels follow the server's collation, which no source records, in a contained database
  as well. There SQL Server compares them by the contained collation, so haruspex claims less than it could.
- A body that names a variable or a temporary table two ways that may be one, `@cafe` and `@café`, is unknown, and the reason names
  both (`SharedSpelling`). It is read where it declares or creates both, since the server refuses a second of one name.
- Every place in `src/` that ignores case by itself is counted by a test, with what it compares (`NameComparisonTests`), so a new
  comparison of names outside `NameComparison` fails the build.
- A window, each name in a `PIVOT` or `UNPIVOT`, and the columns of a `VALUES` list, `OPENXML` or `SELECT … INTO`, are
  refused only where the names surely are, or aren't, one. Where that isn't settled the reason says so, and names the collation.
- `OPENJSON` accepts two columns of one name, and a name reads the first the collation takes for it. A read is unknown where an
  earlier column only may be the one named.
- A name in `ORDER BY` is the select list's before a table's. A query is refused for the table's column only where the name surely isn't
  one the select list gives.
- Two columns of a table variable are compared by the server's collation. Those of the table a function returns are refused where either
  that or the catalog's takes them for one.
- A write that names two columns of a table variable or a temporary table is refused, or taken to fail, only where the two are written
  alike. Two that differ in case or by an accent may be one to the server, so what the module returns is unknown for a table variable's.

- Two names that aren't one may still be one after a change of case, `cafe` and `Café` for example. A name written as neither leaves both unknown
  ([decision 0265](0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md)).

**Alternatives.**

- *Take the database's own collation where nothing says.* It is what most databases have, and nothing would change for anyone. But the
  wrong claim above would stay, resting on an assumption the user never sees.
- *Take a package that says nothing as saying the database's own.* DacFx leaves most options out only where they have their default.
  It leaves this one out always, but for Azure SQL Database.

**In the code:** `CatalogCollations`; `NameComparison.Of`, `NameComparison.Either`, `NameComparison.Is` and
`NameComparison.May`; `DatabaseModel.Names`; `NameMap`; `ObjectsMeant`; `Replacements`; `SharedSpelling`; `NamedWindows`; `PackageReader.CatalogCollationOf`; `ProjectSettings.CatalogCollationOf`.
