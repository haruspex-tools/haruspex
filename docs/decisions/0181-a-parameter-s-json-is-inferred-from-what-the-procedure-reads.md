# A parameter's JSON is inferred from what the procedure reads

**Date:** 7 Dec 2026

**Extends** [decision 0143](0143-a-parameter-s-json-may-be-declared.md), under which a parameter's JSON was typed only by a
declaration.

**Decision.** A procedure's input parameter of a string type (`char`, `varchar`, `nchar`, `nvarchar`, or an alias of one) or of
`json`, not declared and not table-valued, whose every use in the body is a JSON read haruspex understands, takes the JSON
those reads accept. Its schema is a claim about the procedure: **a value it refuses is one a read certain to run fails on, or
one no read keeps.** It never refuses a value the procedure handles without an error; it may accept one the server then
refuses, which only moves the failure to the server.

1. **The reads understood.** `OPENJSON(@p)` and `OPENJSON(@p, '<path>')`, with or without `WITH`, as a source; `JSON_VALUE(@p,
   '<path>')`; `JSON_QUERY(@p)` and `JSON_QUERY(@p, '<path>')`; and `@p IS NULL` or `IS NOT NULL`, which keep and lose nothing.
   Each path is a literal of keys only (`$`, `$.a.b`, `$."order id"`), lax or strict. Any other use, a path that is not a
   literal or has an index or a wildcard, leaves the parameter a string, with a note (`contentNotInferred`) that names the
   first such use and where it is. `ISJSON(@p)` stops it too, with a note of its own (`isjson-test`): a procedure that tests for it may handle text that isn't JSON,
   which a function taking a JSON value can't send.
2. **What a read keeps.** `JSON_VALUE` keeps a string of at most 4,000 UTF-16 units, a number, a boolean and `null`.
   `JSON_QUERY`, `OPENJSON` without `WITH` and a `WITH` column `AS JSON` keep an object or an array whole. A `WITH` column keeps
   what converts from its JSON text without loss, by its type: an integer type keeps an integer in its range and any string;
   `decimal` and `money` a number in range at their scale, and any string; `float` and `real` any number or string; `bit`
   any scalar; date and time types any string, and a number (`20240131` converts); `uniqueidentifier` any string; a string
   type of n a string of at most n, any number and a boolean. A string where only some strings convert is kept with no pattern
   for which: a pattern would have to match SQL Server's conversion exactly. `null` is kept wherever a value is read. A key no
   read names is lost, so an object is closed.
3. **Certain to run** is exactly this, and nothing is added to it by inference: a statement in the body's own list (`BEGIN …
   END` opened), not inside `IF`, `WHILE`, `TRY` or `CATCH`, with no `RETURN`, `GOTO`, `BREAK`, `CONTINUE`, `WAITFOR`,
   `SET ROWCOUNT`, or `SET NOEXEC` or `FMTONLY` on, before it; and in it, either `OPENJSON` as the only source of the statement's own query
   (`SELECT` or `INSERT … SELECT`) with no CTE, `WHERE`, `TOP` or `OFFSET`, or `JSON_VALUE` or `JSON_QUERY` as the whole value
   of a `SET`, a `DECLARE`'s initial value or a select list with no `FROM`. A strict read certain to run makes its key
   required and refuses what it fails on; any other read only keeps. The caller's session is taken to run with `ROWCOUNT` 0,
   as the generated function's does: a caller that sets it may stop a strict read before the item it fails on.
4. **Merging reads.** At each path, the values allowed are those some read keeps, less those a read certain to run fails on.
   Facets of one kind join to the wider. A root read by `OPENJSON … WITH` is the union of an object and an array of that same
   object, and `[]` and `{}` are both accepted where no strict read certain to run fails on them. `OPENJSON … WITH` reads no
   row from `{}`, at the root or at a lax row path, so a key its rows require is never read there: `{}` is accepted unless a
   read of the object's own key fails on it, while `[{}]` and an object with some other key are refused.
5. **A declaration wins.** A declared parameter (0143) is never inferred.

**The IR, 0.49, provisional.** `IrParameter.InferredContent` (`inferredContent`) holds the content, with its object types in
`types`; `IrParameter.ContentNotInferred` (`contentNotInferred`) says why a parameter the body reads as JSON stays a string.
Neither is ever beside `content` or the other. A document that holds either is labelled 0.49, every other as before, so only
the snapshots of parameters that gain one change. The version stays provisional until the maintainer settles it at the merge.

**Emitters.** As for 0143's declared content: the Zod parameter takes the value, checks it, sends `JSON.stringify`'s text and
checks that against the parameter's type. An inferred object is `z.strictObject`, and in JSON Schema
`additionalProperties: false`, whatever the `objects` setting, since a key it would strip is a key the procedure loses.

**Context.** Every read was observed on SQL Server 2025 RTM-CU10 at levels 160 and 170, with the same outcomes
(`ParameterReadObservationTests`): what each read keeps, converts and fails on at the root and below it, that keys are
case-sensitive, and which forms of a strict read run and which don't (`TOP (1)` with a later row lacking the key, a
`WHERE`, a branch not taken, a `SET ROWCOUNT` before it, and `{}` read by `OPENJSON … WITH`). An order's lines read by `insert … select … from openjson(@lines) with (…)`, is certain to run, so
`{"orderID": 3}` against a read of `$.orderId` is refused: no read keeps `orderID`.

Two consequences of the rule, each accepting rather than refusing:

- **`varchar(n)` and `char(n)` count bytes**, and under a UTF-8 collation a character may take up to four. The schema's
  `maxLength` n counts UTF-16 units (Zod) or code points (JSON Schema), so it accepts some strings the column cuts. It never
  refuses a string the column keeps: a string of at most n bytes has at most n characters
  (`A_utf8_varchar_column_s_strings_it_keeps_are_never_refused`).
- **A `bigint` past 2^53** is no JavaScript number: the generated function would send the value `JSON.stringify` gives, which
  is another number. The schema takes only a safe integer as a number, and the digits as a string, which the column converts
  exactly (`A_bigint_past_two_to_the_53_is_refused_as_a_number_and_taken_as_its_digits`).

**Combining with a baseline.** The combined parameter keeps the inferred content only where baseline and candidate infer the
same content, with every type it reaches equal; otherwise it has none, and the parameter is a string, which accepts both.
`contentNotInferred` is kept only where neither side infers content. `check` reports a change to inferred content at the
parameter's JSON, as for a field: a key that becomes required is a change of its presence (`IrComparison`). `IrFit`, which judges whether an application built against a baseline still
fits, compares a parameter's SQL type only, and judges no change to its content, declared or inferred: a read that newly
requires a key is reported, but not refused. Judging it needs a check of one schema's inclusion in another.

**Alternatives.**
- *Leave a parameter with another use an open schema of what can't fail.* No constraint can refuse what a callee or dynamic
  SQL keeps, so the open schema would accept everything, and say nothing a string doesn't.
- *Make a key required by any strict read.* A strict read under `TOP`, a `WHERE` or a branch not taken doesn't run for every
  value; requiring the key would refuse a call the procedure handles (observed).
- *Count a cut string as kept.* Then `maxLength` would never be given, and the caller would learn of the loss only from the
  data. Decision 0054 treats a parameter's own length the same way.
- *`content` with a flag saying it was inferred.* An old reader could take inferred content as declared, and the
  combination's and the declarations' rules differ for the two.

**Consequences.** WideWorldImporters' 36 procedures that insert or update rows from JSON take typed JSON; one, whose
`ISJSON` guard lets other text through, stays a string. A function's parameter, an
`OUTPUT` parameter, and a parameter passed on to a callee stay strings; a later slice may take a callee's inferred schema. No
warning is given where an inference would contradict a declaration, for the same reason.
