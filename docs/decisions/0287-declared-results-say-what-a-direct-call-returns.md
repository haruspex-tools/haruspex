# Declared results say what a direct call returns

**Date:** 30 Dec 2026.

**Decision.** Results declared for a procedure, in the config file or by `haruspex.results`, say what `EXEC` of it returns where nothing holds or stores its result sets. They say nothing of a call:

- under `WITH RESULT SETS`, not even of its first set;
- under `INSERT … EXEC`;
- inside a procedure that either of those runs, however many calls down. So a procedure that calls itself under `WITH RESULT SETS` is read twice: as called directly, where a call in it
  uses a declaration, and as the inner call runs it, where none does.

Such a call is read as if nothing were declared. Over a procedure haruspex can't read, each column the call declares `NOT NULL` may be null and each set may be missing, a table variable's columns may be null unless the table declares them `NOT NULL`, and
[HAR2105](../diagnostics/HAR2105.md) isn't given.

A declaration of a procedure that isn't selected, and that is only called in those ways, is [HAR4203](../diagnostics/HAR4203.md), whose message says so. It is still a warning.

Declared results do cover a call that fails after sending sets, since its caller may take the error and go on.

**Context.** A person declares what they see a procedure return. But a procedure can take another path under those clauses, and then send a set that no direct call sends:

```sql
CREATE PROCEDURE dbo.report AS
BEGIN TRY
    SET STATISTICS XML ON;
    SET STATISTICS XML OFF;
    SELECT 'sent' AS c;
END TRY
BEGIN CATCH
    SELECT CONCAT('caught ', ERROR_NUMBER()) AS c;
END CATCH;
```

Called directly, the `CATCH` never runs. Under `WITH RESULT SETS ((c varchar(20) NULL))` the call succeeds with one row, `caught 11543`. Observed on SQL Server 2025 RTM-CU10 (`ExecObservationTests`):

| What sends the procedure down its other path | Test |
|---|---|
| a set or a value that doesn't match the call's declaration | `A_refused_set_sends_the_callee_down_a_path_no_direct_call_takes` |
| `SET STATISTICS XML ON` or `SET STATISTICS PROFILE ON`, refused before any set is sent (11543) | `A_statement_refused_only_under_a_declaration_sends_the_catch_s_set_first` |
| the same, in a procedure that calls itself under `WITH RESULT SETS` | `A_recursive_call_under_a_declaration_sends_the_callee_down_a_path_no_direct_call_takes` |
| an `INSERT … EXEC` inside one (8164), also before any set is sent | `An_error_only_insert_exec_raises_sends_the_catch_s_set_first` |

In each, a right declaration said "never null" where a NULL arrived, or could.

**Reason.** The declaration is a person's word on what they can observe. Nobody can be asked to know what a procedure would send if a clause they may never have written made it fail. So the declaration keeps the
meaning a person gives it, and haruspex doesn't use it past that.

**A call that fails after sending sets.** With `EXEC dbo.changes` inside a `TRY`, the caller keeps the sets that arrived before the error, and may return normally
(`A_set_sent_before_the_call_fails_is_kept_by_a_caller_that_takes_the_error`). A direct call shows those sets, so the declaration has to allow them. The
[configuration reference](../configuration.md#declared-results-results) says so.

**What this replaces.**

- In [decision 0268](0268-a-declared-not-null-holds-only-where-the-server-checks-it.md): a column that the procedure's declared results say is never null stayed so under a call's own `NOT NULL`. It no longer does.
- In [decision 0276](0276-a-try-may-take-a-declaration-s-error.md): such a column was never null where the declared results said so of every set that could have moved into its place. That rule is gone, since a set that isn't
  among the declared ones may arrive there (`Declared_results_say_nothing_of_a_call_that_declares_its_sets_however_far_out`). The rest of 0276 stands.

**Alternatives.**

- *Trust the declaration for the first set only, which nothing before it can have moved.* `SET STATISTICS XML ON` fails before any set is sent, so the first set may already be the `CATCH`'s.
- *Say that a declaration must cover those paths too.* It would be a rule that nobody could check their declaration against, and a wrong claim would follow from keeping to what they saw.
- *A second declaration, for what a call under those clauses returns.* It is a setting to learn for a case with a simpler way out.

**What it costs.** Where a call keeps `WITH RESULT SETS` over a procedure haruspex can't read, declaring that procedure's results no longer makes a `NOT NULL` column never null. A table variable filled by
`INSERT … EXEC` of one has columns that may be null, unless it declares them `NOT NULL`. Most such columns never are.

**The way out** for `WITH RESULT SETS` is to leave the clause out: the declaration then types the call, and the generated validator checks it. For a value read back from a table, override its path under `paths` with
`"nullable": false`, or filter it in the SQL.

**In the code:** `CallContext.Held`, `Walker.DeclaredUnread`, `CalledDeclarations`; `ResultsAnnotationTests`, `ExecObservationTests.OtherPaths.cs`.
