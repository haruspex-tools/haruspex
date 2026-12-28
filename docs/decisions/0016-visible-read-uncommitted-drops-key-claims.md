# Visible read uncommitted drops key claims; the caller's isolation is assumed

**Date:** 10 Nov 2026

**Decision.** A source read with a `NOLOCK` or `READUNCOMMITTED` hint, or in a statement after the procedure itself sets
`READ UNCOMMITTED`, proves nothing by its keys: a lookup by key there may return more than one row. An isolation level set by
the *caller* is not visible, and haruspex assumes it is not read uncommitted. The documentation says so.

A body's own temporary table or table variable is read as at any other level, by its keys and by how many rows it has: no other session writes it, so nothing moves its rows while a scan reads
them. A global temporary table isn't one.

**Context.** Under read uncommitted a scan can return a row twice while pages split under it, so a key no longer proves "at
most one row". What a `CHECK` proves goes by the same reads
([decision 0251](0251-a-row-no-constraint-judged-keeps-its-columns-types.md)). Microsoft documents the repeated row; it is not observed, since it needs another session splitting pages during the
scan. A scan at the default level can return a row twice too, which was found later and has a rule of its own
([decision 0242](0242-a-scan-can-repeat-or-miss-a-row.md)). What is observed here is how far a procedure's isolation level reaches
(`A_procedures_isolation_level_holds_in_the_procedures_it_calls_and_ends_when_it_returns`).

**Alternatives.**
- *Ignore the hint.* It would claim at most one row where the engine allows two.
- *Be strict about the caller too.* No source shows the caller's isolation level, so every key-based claim would go.

**Reason.** A hint in the source is visible, and dropping the claim it breaks only claims less. The caller's level is not, and
being strict about it would remove every key-based claim haruspex makes. This differs from
[`COUNT`](0014-count-is-nullable.md), where being strict costs one `.nullable()`: the assumption is made only because the
cost of strictness is so much higher, and it is stated rather than hidden.

**In the code:** `BoundSource.Uncommitted`, set in `Binder`; `FlowState.ReadUncommitted`; the Inference README, "How many
rows"; `ReadUncommittedTests`, `ReadUncommittedObservationTests`.
