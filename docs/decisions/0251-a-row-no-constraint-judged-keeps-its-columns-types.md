# A row no constraint judged keeps its columns' types, and nothing a constraint proves

**Date:** 25 Dec 2026

**Decision.** A table read `FOR SYSTEM_TIME`, in any form, keeps of each column its type, its length and `NOT NULL`. Nothing that a `CHECK`
proves is claimed of it, no key bounds its rows, the primary key included, and a computed column is of its type alone, and may be null unless it is declared
`NOT NULL`. A `TOP (1)` still bounds the rows, and what the query's own filter proves stays.

It holds for every table under a view that is read so, through other views and inline functions. It doesn't reach a scalar function, which reads the
current rows.

A lookup `AS OF` by a whole key gets no warning HAR2111, on the table, on a view or in a view's own query: it already does what the warning advises.
Its rows are claimed as many all the same.

**Context.** A constraint judges the rows that are current when it is made, and those written since. A system-versioned table keeps its older rows in another
table, which no constraint of the first is asked about, and `sys.check_constraints` says the constraint is trusted. So each of these came back from a
read of the past (`GuaranteeObservationTests`):

- a value outside a trusted `CHECK`, by every form of the clause, and two rows that share a unique key added later;
- one row twice, `AS OF`, by its primary key. The read takes the current rows and then the history, and a row that another session updates between the two is in both.
  Under `SERIALIZABLE` it was a deadlock instead;
- a computed column's value by the definition it had then: another text, or NULL where today's expression is never null;
- a row whose trusted foreign key names a parent that is gone. Nothing is claimed from a foreign key, so that changes nothing.

What stays is what the server holds the history to. It refuses a change to a type, a length or `NOT NULL` that a history row doesn't fit, and won't turn versioning on over
a history whose columns differ.

A view over an inline function gave the old row, the current one or both, by how it was called, so nothing finer than the rule above would hold for one.

**Alternatives.**

- *Keep the primary key for `AS OF`.* It is one version of each row, but for that race. The claim is "at most one row" with no word of a race, and `TOP (1)` gives it for certain.
- *Compare the constraint's age with the history.* No source shows either.
- *Drop the facts only for a table the project versions.* A clause on any other is refused, so the table that is read always is one; a table joined to it in a view
  loses its facts for nothing, which only claims less.

**In the code:** `Cardinality.MayBeHistory` and `Cardinality.IsJudged`, which decide it in one place; `RowsRead`; the Inference README, "History rows"; `RowsNotJudgedTests`.
