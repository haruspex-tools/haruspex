# Names that differ only in case are an error

**Date:** 24 Nov 2026

**Superseded in part** by [decision 0220](0220-names-are-compared-as-the-collation-compares-them.md) (15 Dec 2026): outside the
namespaces this record guards, names are compared as the collation compares them. Matching without case finds what matching by
case finds only for ASCII names under a collation that doesn't compare them by more than case, and only once a name's trailing
spaces are dropped.

**Superseded in part** by [decision 0265](0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md) (28 Dec 2026): a reference in
another case than its name isn't always refused where names are compared by case. It may be another name of the namespace, one that differs from it by an accent too.

**Decision.** Two names in one namespace that differ only in case are an error (HAR1022), which stops the run. The namespaces
are a table's and a table type's columns, a schema's objects, and in each procedure, function, trigger and query file its
parameters and variables, its temporary tables, and the columns of each table it declares or creates. Two objects of one kind
remain HAR1002, whose message now names both spellings. Otherwise names keep being matched ignoring case. The maintainer chose
this on 24 Nov 2026, of the alternatives below.

**Context.** Every layer matches names ignoring case (`ObjectName`, `LocalName`, `ITable.Column`). That is an assumption, not
SQL Server's rule. A database's collation decides how its columns and objects are compared, and the server's how variables,
temporary tables and the tables a body declares are (observed on a database of `Latin1_General_100_CS_AS` on a server of
`SQL_Latin1_General_CP1_CI_AS`: the database takes two columns `[Code]` and `[code]` and a table `dbo.Thing` beside a view
`dbo.THING`, while the batch refuses `@Total` beside `@total` (134), `#t` beside `#T` (2714) and two such columns in a
temporary table or a table variable (2705)). With no such pair in a namespace, matching without case finds what matching by
case finds for any script that deploys, since a reference written in another case than its name is refused where names are
compared by case. With one, a reference to either was read as the first: `[code]` with `[Code]`'s `varchar(10)`, and `[Qty]` with
`[qty]`'s `CHECK` and nullability, where the server returns an `int` that may be null and one that is never null.
[Decision 0107](0107-names-that-differ-only-in-case-are-unknown.md) made such a reference unknown.

**Alternatives.**
- *A reference to either is unknown* (decision 0107). Sound, and it types the rest of the project, but it rests on finding the
  pair at each of the many places a name is matched, and the model's other lookups by column name were left unguarded.
- *Match names by case where the collation is case-sensitive.* Complete, but every comparison in the model and the binder would
  take a collation, a variable's being the server's, which no source records.

**Reason.** One check where each namespace is read guards every comparison after it, and a project that holds such a pair is
rare and fixed by a rename. The check runs once the model is read (`CaseVariants`), for a folder of scripts, a project and a
DACPAC alike, and when a query file is read, whose parameters are every spelling it uses. Decision 0107's unknowns stay, for the
pairs reading doesn't see: the columns of a derived table, a CTE, a view or a temporary table `SELECT … INTO` makes, and a
column `ALTER TABLE #t ADD` adds beside one that differs from it only in case, which a database that compares names by case
takes, and a model built by other code.

Two bodies' names are no pair, so a caller's `#t` and a callee's `#T` are no error: a case-insensitive server takes them, and
the callee's `#t` is then its own `#T` (observed). On a case-sensitive server it is the caller's, so a call whose callee creates a
temporary table whose name differs only in case from one the caller holds is not followed, and its results and what follows
it are unknown, naming both (`Walker.CaseVariantTemps`). A callee that only reads `#T` is followed: on a case-sensitive server
the read fails, so no type it is given is wrong.

**Added 28 Dec 2026: a definition that replaces another.** A second `CREATE` of a name in another case is refused where case doesn't count, so it is an error whatever
the collation. `CREATE OR ALTER` isn't: it replaces `dbo.Cafe` by `dbo.cafe` there, and makes a second object where case counts, without an error either way. The same holds of a
`CREATE` after a `DROP … IF EXISTS` or a drop under `OBJECT_ID` that names the object in another case (observed: `ExecObservationTests.Definitions.cs`). The reader took each for a
replacement. Now the collation says: one that ignores case makes it a replacement, one that counts case makes it HAR1002, and where that isn't known the definition is in doubt, so
what reads it is unknown. An error there would stop projects that deploy, since most databases ignore case. Nothing later in the script settles the doubt, as each statement may be
about either object. An `ALTER` is refused where no object of its name stands (208), as a `DROP` without `IF EXISTS` is (3701), and haruspex takes an `ALTER` for the object's.

**A known gap.** An object of the other name may have stood before the script, which shows nothing of it. Where case counts, both then stand, no statement fails, and the `ALTER` changes the other one: beside a `dbo.obj` that stood already,
`CREATE` of `dbo.Obj` and `ALTER` of `dbo.obj` leave `dbo.Obj` as it was created (observed 29 Dec 2026, of a procedure, a view and a scalar function). Yet `dbo.Obj` is given the altered definition here, so its type may be wrong.
A table has the same gap. A primary key or a unique index that a statement adds to `dbo.obj` is taken for `dbo.Obj`'s, which takes two rows with one key while haruspex claims at most one; and a check that a statement validates again on
`dbo.obj` is taken to hold of `dbo.Obj`'s rows. Writing each name in one case doesn't have the gap.

A plain `CREATE` of a name in another case isn't an error where what it follows may have been rolled back ([decision 0264](0264-a-definition-counts-only-where-it-is-surely-committed.md)):
whether it was, and whether case counts, decide between one object and two (observed: `UncommittedDefinitionObservationTests`). So the object is in doubt for the rest of the script, for the transaction. Nor is one after only
an `ALTER`, unless case surely counts, and that `ALTER` is the doubt.

**In the code:** `CaseVariants`, `SchemaDeclarations.Twice`, `ScriptDefinitions`, `Walker.CaseVariantTemps`; tests in `CaseVariantsTests`,
`SqlProjectTests`, `ConstructTests.CaseVariants.cs`, `BindingObservationTests` and `NameComparisonObservationTests`.
