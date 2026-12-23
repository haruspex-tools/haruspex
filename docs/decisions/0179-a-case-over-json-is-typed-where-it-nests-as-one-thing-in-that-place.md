# A CASE over JSON is typed where it nests as one thing in that place

**Date:** 6 Dec 2026

**Amends** [decision 0088](0088-a-type-that-depends-on-folding-is-typed-where-the-server-never-folds.md), which typed a
`CASE` or `IIF` over JSON only where it is text in every place it may nest.

**Decision.** A `CASE` or `IIF` with a result of `nvarchar(max)` JSON built here is typed by where it stands, not only by
what holds everywhere. Four rules:

1. **`IS NOT NULL` counts as never folded only at a level known to be 160 or above.** At 130, 140 and 150, under
   `OPTION (RECOMPILE)`, the server folds `c IS NOT NULL` to TRUE wherever it can prove `c` is never NULL: declared NOT NULL,
   a `CHECK (c IS NOT NULL)`, a `WHERE` or a join that rejects NULL. `json_object`, `json_array`, `json_modify` and the JSON
   aggregates then nest the `CASE` as JSON. Elsewhere such a `CASE` is unknown, with a reason that names the level, and says how
   to give it where haruspex reads one from that kind of source (a `.sqlproj`'s `CompatibilityMode` or `DSP`).
   **Amended 23 Dec 2026: nor does `IS NULL` of a column on an outer join's optional side.** The server folds it to TRUE where it can
   prove that no row matches: at level 170 in a plain `LEFT JOIN … WHERE t.id IS NULL`, and from 140 where the join's condition can't
   hold. Such a `CASE` is unknown, unless a filter proves the row there.
2. **Directly a column of a `FOR JSON` query, `PATH` or `AUTO`, it is text** when its first condition is never constant.
   `FOR JSON` decides how a column nests when it derives the column's type, before any plan folds a parameter or a column, and
   there a last result of JSON built here does not make it JSON. And a `CASE` or `IIF` directly a column the statement
   returns as rows, where folding can't change the text, is JSON text whatever its conditions: its own select list's
   column, returned to the caller or stored by `INSERT … EXEC`, is the text of the result taken, folded or not. A derived
   table's, a CTE's, a view's or a function's column is not one: a later query reads it and may nest it as JSON.
3. **Directly a value of `json_object` or `json_array`, it is JSON** when its last result is JSON built here and every
   other result is JSON or NULL. Not folded, such a `CASE` nests as JSON; folded, the result it is folded to does. Not
   `json_modify`'s new value: it nests such a `CASE` as JSON over a whole table but as text under a filter, a join or `TOP`,
   so the plan decides there.
4. **Everything else stays unknown**, with a reason that says which part fails and, where every result is JSON, NULL or a
   literal that is a JSON document, that `json_query` around it makes it JSON wherever it nests. Around any other result
   `json_query` is error 13609, so the reason doesn't offer it.

**Context.** Slice P25 observed every condition and last result in each place a value nests, at levels 130 to 170, as written
and under `OPTION (RECOMPILE)`, through `sp_executesql`, procedures (with `WITH RECOMPILE` too), `EXEC … WITH RECOMPILE`,
batches, a recompile from a temporary table, and level 170's optional parameter plan optimisation (`FoldingObservationTests`).
Two findings drove it. Decision 0088's rule typed `c IS NOT NULL` as text everywhere, which was wrong at 130 to 150 under
`OPTION (RECOMPILE)` in the constructors and aggregates: a soundness bug, fixed first. And the places differ more than 0088
assumed, but each is stable: `FOR JSON` folds only literals, whatever the plan, and `json_object` and `json_array` nest a
`CASE` whose last result is JSON built here as JSON, folded or not, in every query. Only `OPTION (RECOMPILE)` folds a parameter's or a variable's value;
procedure `WITH RECOMPILE`, `EXEC … WITH RECOMPILE`, a deferred compile and the optional parameter plan optimisation don't.

**Alternatives.**
- *Keep 0088's single rule, typing only what is text everywhere.* Sound once rule 1 is applied, but it leaves unknown the
  commonest forms, a `CASE` on a parameter as a `FOR JSON` column and a `CASE` ending in `json_object` as a constructor's value,
  each of which nests one way only where it stands.
- *Treat a level not stated as 160 or above, the default of current servers.* A database keeps the level it was created at
  or restored with, so a script's server says nothing about it; claiming text where JSON may come out is the wrong direction.
- *Type a `CASE` on a parameter in a constructor as text, since `OPTION (RECOMPILE)` is visible in the statement.* A Query Store
  hint or a plan guide adds it without changing the source.
- *Type a `CASE` in a derived table or a function by the place its reader puts it.* The column nests as its reader nests the
  `CASE`, but threading the reader's place through derived tables and functions is more than the forms seen need.
- *Keep the type over an outer join that no `WHERE … IS NULL` follows* (weighed 23 Dec 2026). A view's or an inline function's reader can
  add that filter, so it could hold only for a statement's own result, and there it would rest on which joins the optimiser can see
  to be empty. No fixture and no public corpus has a `CASE` over JSON that the simple rule makes unknown, so it stays simple.

**Consequences.** A folder of scripts records no level, so a `CASE` over JSON on `IS NOT NULL` in a constructor or aggregate
is unknown there, where it was text; a project that states 160 or above types it again. A config setting for a folder's
level would type it too; until one exists, the reason doesn't offer it. `CHOOSE`, a `CASE` with a string
literal result beside JSON built here, a `CASE` in a JSON aggregate, and a derived table's or function's column stay
unknown. A `CASE` that is a `FOR JSON` column over JSON built here comes out as an escaped string, which callers may not
expect; `json_query` around it makes it an object.
