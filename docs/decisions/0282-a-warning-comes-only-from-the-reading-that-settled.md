# A warning comes only from the reading that settled

**Date:** 29 Dec 2026.

**Decision.** A solver that reads a text again until what it assumes holds gives only the warnings of the last reading. Where it never settles, or stops before it has read the whole
text, that reading gives only the warnings that stay true whatever a later one would find: those that say what some value or some path may do. One that says what none does,
[HAR2102](../diagnostics/HAR2102.md) or [HAR2105](../diagnostics/HAR2105.md), is not given then.

**Context.** A `WHILE` loop, a statement that assigns a variable it reads, a recursive CTE, a recursive function and a recursive procedure are each read several times, from a little more each time
([the guide, chapter 6](../internals/06-flow-joins-and-fixed-points.md)). A warning was given as soon as any reading found it, and never taken back. The first pass of a loop knows only the JSON
from before the loop, so a path to a key that the loop's body adds was said never to be there (`A_path_that_only_a_later_pass_finds_has_a_value`). The first walks of a recursive procedure
know only some of what its calls of itself return, so a declaration that every such call meets was said to fail each of them (`A_recursive_call_sends_as_many_sets_as_it_declares`).

A `GOTO` that jumps back makes a loop too. That loop isn't followed, so the results are unknown, but what is above it runs again after what is below. So such a body is read as one that never settles. That
is asked of the text, since a walk may stop, at dynamic SQL for one, before it reaches the jump.

**Reason.** Each reading before the last starts from too little. What it finds is there, since a later reading only finds more; what it doesn't find may be.

A result that is kept, such as a procedure's from one context, is worked out once, and that may be in a reading whose warnings are left out. So its own warnings are kept with it and given each time
it is used, or given at once where it rests on nothing that its reader assumes, as a view's does.

**Alternatives.**
- *Take a warning back where a later reading of the same place doesn't give it.* [HAR2113](../diagnostics/HAR2113.md) does so. A place read for two callers may fail for one of them alone, and that warning
  would be lost.
- *Give no warning at all where nothing settles.* That would lose warnings that are true, such as a column without a name in a loop that returns a result set.

**What it costs.** Some true warnings are no longer given, of a path that is never there (HAR2102) and of a call that always fails (HAR2105):
- in a loop that returns a result set, runs dynamic SQL, or has another call or statement haruspex can't follow. It is read once, since the results are unknown whatever a second pass finds;
- in a loop or a recursion that never settles, even where the warning is of a call of another procedure, which no later reading would change;
- anywhere in a body with a `GOTO` that may jump back (`Only_a_body_with_no_jump_back_is_warned_of_what_never_happens`);
- in a multi-statement function that only such a loop, recursion or body reads, even of its own text, since such a function is read only for its callers. A procedure is read on its own too, so it keeps its warnings.

**In the code:** `WarningLog`, `BodyLabels.MayRepeat`; `SettledWarningTests`.
