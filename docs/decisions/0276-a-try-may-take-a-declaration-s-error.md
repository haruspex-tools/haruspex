# A `TRY` may take a declaration's error

**Date:** 30 Dec 2026.

**Decision.** `EXEC … WITH RESULT SETS` no longer proves that a call which succeeds returned every declared set. A declared set may be missing:

- where the called procedure sends, inside a `TRY` whose `CATCH` may go on, a set that SQL Server may refuse in that place: one of another width, of a type that doesn't convert, or of a type
  haruspex doesn't know;
- always, where what the call runs isn't read, such as dynamic SQL. There is no exception for a string that is written in the SQL.

A set that surely fits claims what it did before, inside a `TRY` or not. So a right declaration of a procedure that is read, of types haruspex follows, loses nothing.

[HAR2105](../diagnostics/HAR2105.md) isn't given where the `CATCH` may go on, and [HAR2104](../diagnostics/HAR2104.md) then says that the error may be taken.

**Context.** [Decision 0142](0142-a-call-s-declared-result-sets-are-its-type.md) took the server's error for proof: a call that got the wrong set failed. But the server raises that error at the statement
that sends the set, inside the called procedure, so any `TRY` round that statement takes it (`A_set_whose_error_the_callee_takes_does_not_arrive_and_keeps_its_place`):

```sql
CREATE PROCEDURE dbo.sends AS BEGIN TRY SELECT 'a' AS v, 'b' AS w; END TRY BEGIN CATCH END CATCH;
CREATE PROCEDURE dbo.declares AS EXEC dbo.sends WITH RESULT SETS ((v varchar(10) NOT NULL));
```

`EXEC dbo.declares` succeeds and returns no result set. Before this decision, haruspex said that every call fails.

Only the error for too few sets (11536) can't be taken inside, since it is raised once the procedure has ended.

**A refused set keeps its place.** The next set is held to the next declared one. So with two declared and the first refused, the client gets one set: the second declared one. The place counts for a
declaration further out too, even for a set refused because there were too many
(`A_set_that_an_inner_declaration_refuses_uses_a_place_of_the_one_further_out`). So `ResultTrack` counts places, and only `ResultTrack.Received` turns them into what a client gets.

**Reason.** What the server does is only proof of a set where the error can't be taken. Dynamic SQL may hold such a `TRY` itself, so "always present" is never proved of it.

**The way out.** Leave `WITH RESULT SETS` out of the call, so that nothing refuses the set, and declare the results in the [config file](../configuration.md#declared-results-results): the callee's or, for a direct
`EXEC (N'…')` or `sp_executesql`, which has no name to declare, the calling procedure's (`A_set_of_a_call_that_is_not_read_is_sure_to_arrive_only_where_the_call_declares_none`). What it costs is that
the server no longer converts the values.

Declared results don't make a set certain while the call keeps the clause. They say which sets arrive, not how many were refused in the callee before one, and each of those used a place, so a right set may be one too
many (`Declared_results_do_not_say_how_many_places_were_used`). For the same reason a column declared `NOT NULL` is never null only where the callee's results say so of every set that may have moved into its place
(`A_place_used_in_the_callee_moves_a_set_that_may_hold_a_null_into_the_next_one`). And they name no SQL type: a `json`, an `xml` or a `sql_variant` column is truthfully declared a string, a `sql_variant` a number too, and the server refuses each
for a `varchar`. The calling procedure's results can't be declared there either: haruspex infers them, so a declaration that the set is always there disagrees (HAR4201,
`Declaring_the_caller_s_results_does_not_make_a_set_held_to_a_declaration_certain`).

**Alternatives.**
- *Read a string that is written in the SQL, and keep the claim where it holds no `TRY`.* No dynamic SQL is read, and a rule for one kind of string would be a claim of its own to prove.
- *Mark the refused set as missing where it stands.* The document promises that the sets a client receives are the first ones listed, so a missing first set with a certain second one would break every reader.
- *A reason of its own.* `not-run` with a detail says it, and a new reason is a change that every reader has to learn.

**What it costs.** A declared set over dynamic SQL may now be missing, though it almost never is. Where several are declared, the first to arrive may be any of them, so its type is the union of them all. A set of a type haruspex doesn't know loses its place among the certain ones where a `TRY` is round it, even if the
declaration is right.

**In the code:** `Walker.Held`, `Walker.RaisesAgain`, `Produced.ErrorMayBeTaken`, `ResultTrack.Received`; `ExecTests.RefusedSets.cs`, `ExecObservationTests.RefusedSets.cs`.
