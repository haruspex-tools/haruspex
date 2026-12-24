# `inserted` under an `INSTEAD OF` trigger is the row proposed

**Date:** 24 Dec 2026

**Decision.** Where a table has an `INSTEAD OF` trigger for the write, a column of `inserted` read by `OUTPUT … INTO` keeps its declared
type and nothing else. It may be null, for a reason of its own, `proposed-row`, and no `CHECK`, least length or declared JSON is claimed of
it. This holds of every column under an `INSERT`, or a `MERGE` with an `INSERT` action. Under an `UPDATE`, or a `MERGE` that
updates and never inserts, it holds of the columns the `SET` names and of every computed column; the rest are the stored row's. `deleted` is the stored
row, as before.

**Context.** An `INSTEAD OF` trigger runs in place of the write, so `inserted` holds the row as the statement proposed it, before the table has
checked or completed it. We read it as a stored row, and claimed that a `NOT NULL` column is never null and that a `CHECK` holds.
Observed at compatibility levels 130 and 170: a `NOT NULL` column can be `NULL`, a persisted computed one among them, a value the
`CHECK` refuses comes through, an identity is 0 and a `rowversion` is `NULL`, while a default is given. The same holds through a CTE or
a derived table (`Output_into_gives_the_row_proposed_under_an_instead_of_trigger`).

`ISNULL` doesn't help there. The server goes by the declaration, so it drops an `ISNULL` whose first argument is a `NOT NULL` column, and
`ISNULL(inserted.quantity, 0)` is `NULL` where the statement gave `NULL`. An `ISNULL` whose first argument may be null for this reason therefore
stays nullable. `COALESCE`, `CASE` and `IIF` of the column itself are read as written, and their result is never null as before. A
`COALESCE` over such an `ISNULL` is not: from level 160, `COALESCE(ISNULL(inserted.quantity, 0), 1)` is `NULL` too, so an argument of
`COALESCE` that holds an `ISNULL` keeps the reason, whatever follows it (`Isnull_over_a_column_never_null_is_null_in_the_row_proposed_where_that_column_is`).

**What it gives up.** The server keeps an `ISNULL` over most expressions of such a column, `inserted.quantity + 1` among them, and those are said to
be nullable too. An identity the statement doesn't give is 0, never null, and a default the statement doesn't replace isn't null either. Both are said
to be nullable all the same: telling them apart needs the statement's column list and `IDENTITY_INSERT`, for a number that identifies no row.

**What it doesn't change.** `OUTPUT` without `INTO` fails on a table with an enabled trigger (334), so it is typed as the stored row, which it
gives when the trigger is disabled. A disabled trigger changes nothing on the server, but a project doesn't surely say that one is disabled, so
`OUTPUT … INTO` counts it. `inserted` through a view or a synonym was already unknown.

**Alternatives.**

- *Make such an `OUTPUT` unknown.* The type is certain, and most of these columns are used for their type alone.
- *Give the reason `nullable-column`.* The column isn't declared nullable, and a reader sent to its declaration would find it `NOT NULL`.
- *Warn of it as well.* Reading 0 for a new row's identity is likely a mistake, but the reason says it where the value is read.

**In the IR.** The rule is added within 0.49, as no release has carried that version
([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)), and a document that uses it is labelled 0.49, as one with
`key-unusable` is ([decision 0193](0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md)).

**In the code:** `Typer.Proposed` and `Typer.FromColumn` in the inference, `SchemaRules.ProposedFacts` in Semantics, and
`IrDocument.NewNullRules` in the IR.
