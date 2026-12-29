# A callee that isn't all read can only send more sets than are read

**Date:** 29 Dec 2026.

**Decision.** Under `INSERT … EXEC`, where a call in the callee isn't followed (dynamic SQL, for one), `EXEC … WITH RESULT SETS` over that callee:

- is said to fail every call ([HAR2105](../diagnostics/HAR2105.md)) only where the sets that are read are already more than the declared ones on every path (11535);
- is said nothing else of: not that there are too few sets (11536), nor of a set's width (11537), nor of a column narrower than the callee's ([HAR2104](../diagnostics/HAR2104.md));
- types the rows by the declared sets, whose `NOT NULL` columns may be null, as [decision 0268](0268-a-declared-not-null-holds-only-where-the-server-checks-it.md) has it for a query that isn't read.

**Context.** Outside `INSERT … EXEC`, a call that isn't followed makes the callee's results unknown. Inside it, the walk goes on and remembers that some rows aren't known (`Walked.Unread`), since the rows
only go into a table. The check of the declared sets didn't look at that, and counted sets that aren't read as none. So a procedure that runs dynamic SQL under `WITH RESULT SETS` was warned of as
failing every call, and claimed to return nothing after that, where SQL Server ran it and stored the rows.

SQL Server holds such a call to its declaration as it does any other: the same 11535, 11536 and 11537, over dynamic SQL as over a body that is read
(`A_declaration_over_dynamic_sql_is_held_to_what_it_sends_under_insert_exec`).

**Reason.** What isn't read may send any number of sets, at any place. It can't take back a set that was sent, so too many stay too many. The place of a set that is read isn't known either, once
one that isn't read may come before it, so nothing can be said of its width or its columns.

**Alternatives.**
- *Keep the width of the sets that come before the first call that isn't followed.* Their places are known. The walk would have to keep where that call was on each path, for a warning alone.
- *Make the results unknown, as outside `INSERT … EXEC`.* The declaration does type the rows, so that would claim less than is known.

**What it costs.** Two warnings that were right are gone where part of the callee isn't read: of too few sets, and of a set of another width.

**In the code:** `Walker.CallDeclared`, `Walker.NeverMatches` (`Walker.ResultSets.cs`), `ProcedureCalls.Assumption`; `ExecTests.UnreadSets.cs`.
