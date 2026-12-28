# A row no constraint judged keeps its columns' types, and nothing a constraint proves

**Date:** 25 Dec 2026

**Decision.** A table read `FOR SYSTEM_TIME`, in any form, keeps of each column its type, its length and `NOT NULL`. Nothing that a `CHECK`
proves is claimed of it, no key bounds its rows, the primary key included, and a computed column is of its type alone, and may be null unless it is declared
`NOT NULL`. A `TOP (1)` still bounds the rows, and what the query's own filter proves stays.

It holds for every table under a view that is read so, through other views and inline functions. It doesn't reach a scalar function, which reads the
current rows.

A table read uncommitted, by a `NOLOCK` or `READUNCOMMITTED` hint or at a level that the procedure or one that calls it sets, keeps nothing that a `CHECK`
proves either. Its keys went already ([decision 0016](0016-visible-read-uncommitted-drops-key-claims.md)), and the two go by the same reads. A temporary table and
a table variable keep theirs.

A lookup by a whole key gets no warning HAR2111 for either, `AS OF` or uncommitted, on the table, on a view or in a view's own query: it already does what the warning advises.
Its rows are claimed as many all the same.

**Context.** A constraint judges the rows that are current when it is made, and those written since. A system-versioned table keeps its older rows in another
table, which no constraint of the first is asked about, and `sys.check_constraints` says the constraint is trusted. So each of these came back from a
read of the past (`GuaranteeObservationTests`):

- a value outside a trusted `CHECK`, by every form of the clause, and two rows that share a unique key added later;
- one row twice, `AS OF`, by its primary key. The read takes the current rows and then the history, and a row that another session updates between the two is in both.
  Under `SERIALIZABLE` it was a deadlock instead;
- a computed column's value by the definition it had then: another text, or NULL where today's expression is never null;
- a row whose trusted foreign key names a parent that is gone. Nothing is claimed from a foreign key, so that changes nothing.

A writer puts its row in the table and then judges it. A read that takes no locks meets the row between the two, and gives a value that the server then refuses (547). It did so by either
hint, by the level, through a view, an inline, a scalar and a multi-statement function, and under `MAX`. A NULL that is about to be refused was never in the table, so `NOT NULL` stays. A
write waits for the row it changes whatever level it reads at, and sends no row that it refuses. Only its own session writes a temporary table or a table variable.

What stays of a history row is what the server holds the history to. It refuses a change to a type, a length or `NOT NULL` that a history row doesn't fit, and won't turn versioning on over
a history whose columns differ.

A view over an inline function gave the old row, the current one or both, by how it was called, so nothing finer than the rule above would hold for one.

**Alternatives.**

- *Keep the primary key for `AS OF`.* It is one version of each row, but for that race. The claim is "at most one row" with no word of a race, and `TOP (1)` gives it for certain.
- *Compare the constraint's age with the history.* No source shows either.
- *Keep a `CHECK`'s facts under `NOLOCK`, and state it as an assumption.* The hint is in the source, and dropping what it breaks only claims less, as for keys. A project is to be able to accept it by name (`checksHoldUnderNolock`), which isn't built ([decision 0245](0245-a-team-can-accept-a-rare-race-by-name.md)).
- *Keep the facts of `inserted` and `deleted` at `READ UNCOMMITTED`.* They would hold, as above. It needs a rule for them alone, since a computed column of one may call a function that
  does read uncommitted, and few writes at that level return a column with a `CHECK`.
- *Read a hint that overrides the level, such as `READCOMMITTED` in a statement at `READ UNCOMMITTED`.* It would keep facts that hold. It is rare, and the keys aren't kept for one either.
- *Drop the facts for a scan that a hint asks for too.* A scan at `READ COMMITTED` may meet a row twice, but only a row that was judged.
- *Drop the facts only for a table the project versions.* A clause on any other is refused, so the table that is read always is one; a table joined to it in a view
  loses its facts for nothing, which only claims less.

**In the code:** `Cardinality.MayBeHistory` and `Cardinality.IsJudged`, which decide it in one place; `RowsRead`; the Inference README, "History rows"; `RowsNotJudgedTests`.
