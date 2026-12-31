# A derived table, CTE or construct SQL Server refuses refuses its module

**Date:** 21 Dec 2026

**Decision.** A view, function, procedure, trigger or query file whose derived table, CTE or `VALUES` list SQL Server refuses
for its columns, that holds a construct the declared compatibility level refuses at `CREATE`, or whose write
[decision 0227](0227-a-compound-assignment-to-a-column-is-its-operation-stored-in-the-column.md) finds refused at `CREATE`,
never exists, and so does a view or inline function over a built-in rowset function the declared level doesn't have. What reads it is
unknown, in every kind of module, and the module gets [HAR2109](../diagnostics/HAR2109.md) where the refusal is sure, as
[decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) gives it for a view's columns. Where the
definition also names something that may not exist when it is created, the reason says what may happen instead, and there is no warning. A
query file is unknown with the same reasons, and warned of by
[decision 0266](0266-a-query-file-sql-server-refuses-to-run-is-warned-of.md).

**Context.** Each was typed: a procedure returned the result set of a statement the server never compiles, a view its columns,
a multi-statement function its declared table and a scalar function its declared type. Observed on SQL Server 2025 at
compatibility 160 and 170 (`RefusedDerivedTableObservationTests.cs`), in a view, an inline, multi-statement and scalar
function, a procedure, a trigger and a batch alike:

| A derived table, CTE or `VALUES` list | Error |
|---|---|
| A column without a name, and no column list | 8155 |
| Two columns of a name the collation takes for one, and no column list | 8156 |
| A name twice in its column list | 8156 |
| A column list shorter than its query or rows | 8158 |
| A column list longer than its query or rows | 8159 |
| Rows of different numbers of values, in a `VALUES` list | 10709 |

A derived table under `EXISTS`, in a scalar subquery, after `APPLY`, in a `MERGE`'s `USING`, inside another derived table, in a
recursive CTE and after a `RETURN` counts the same. The second query of a `UNION` needs no names, and a column list of the right
length makes the query's own names irrelevant.

A construct the level refuses at `CREATE` with an error of its own ([decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md):
`REGEXP_LIKE` below 170, a `WINDOW` clause below 160, `TRY_CONVERT` below 110 and the table's other such rows) refuses every kind
of module, over a missing table too.

A write decision 0227 finds refused at `CREATE` refuses every kind of module that can hold it, a multi-statement or scalar
function and a trigger as well as a procedure (observed: `RefusedObjectObservationTests.Assignments.cs`): a variable set beside
a column of a permanent table or a table variable that it can't hold (425, 426, 4187, 549, 42204), a column set twice (264), and a
variable set beside a column in a `MERGE` (10723), whatever the `MERGE` writes.

**The order.** Where several apply, the server reports one, observed by
`Where_several_derived_tables_are_refused_the_server_reports_one_first`: first what it refuses as it parses the text, in the
text's order, before anything bound: a construct the level refuses, a `MERGE` that sets a variable beside a column (10723), and
`FOR XML` or `FOR JSON` on a query of a set operation (1086), over a missing table too (observed:
`What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order`, for 195 and 10762 among the level's errors); then the
statements in order; in a statement, its `WITH`'s CTEs in order, a name an earlier CTE has (239) at that CTE, before its
query, and after the earlier CTE's own refusal; in a query, its `FROM` (its sources left to right, an `ON` after its join's
sides), `WHERE`, `GROUP BY`, `HAVING`, the select list, then `ORDER BY`; a derived table's contents before its own columns; in
an `UPDATE` or `DELETE`, its `FROM` and `WHERE` before its `SET`. In an `UPDATE`'s `SET`, a variable a clause can't hold as that
clause is bound, and a column set twice once every clause is; in a `MERGE`, a column set twice after its `USING` and before
what its `SET`'s values hold. A `FOR JSON` derived table's or CTE's names are checked where it is, before its own columns: a
column without a name (13605) anywhere before a name twice, which `PATH` refuses (13601) and `AUTO` takes. In one relation, a
column list's length before a name twice in it; without one, a column without a name anywhere before a name twice. The warning names the first of these the module holds,
which is the error the server reports unless an error haruspex doesn't check comes before it: a column named where only
another source has it, which [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) counts as found and
the server refuses for 207. The module is refused either way. Where the 207 is in an earlier statement of a procedure, trigger,
multi-statement or scalar function or batch, the server was seen to report it and then the error the warning names (8155, 8156,
8158 or 425; `A_column_its_source_lacks_is_reported_before_a_later_refusal_and_both_are_given`); in a view or inline function,
where both stand in one statement, that isn't observed.

**Names the project doesn't create.** A view or inline function resolves every name at `CREATE`, so over a missing table it is
refused for that (208) instead: it is refused either way. A procedure, trigger, or multi-statement or scalar function waits to
resolve a statement whose first source is missing (deferred name resolution), and then checks that statement's derived tables
only when it runs: the server creates it, and it fails at the statement (observed:
`A_derived_table_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs`). A missing name later in the statement, or in
another statement, does not defer it, and the server refuses it at `CREATE` as if none were missing (observed:
`A_procedure_is_refused_for_a_derived_table_wherever_it_stands_unless_its_names_wait_until_it_runs`). An `UPDATE` that reads a
missing table, in its `FROM` or in a subquery of its `WHERE`, is deferred the same way, and its refused `SET` is met only when it
runs (observed: `An_assignment_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs`). So is a write whose target
isn't there. A target that is an alias of a source in the write's own `FROM`, or the own name of one without an alias, is that source; an alias further in, in a derived
table, a CTE, what an `APPLY` reads or a subquery, isn't one it can name (observed: `An_alias_out_of_a_target_s_reach_leaves_it_a_table_not_there`).

**A rowset function the level doesn't have**, `OPENJSON` and `STRING_SPLIT` below 130, `GENERATE_SERIES` below 160, and
`REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` below 170, is taken for an object that isn't there (208), wherever it stands: in
`FROM`, under `EXISTS`, in a subquery of the select list, in a CTE or after `CROSS APPLY`. So a view or inline function over one
is refused, in its place in the order beside a derived table's error, and any other module is created and fails at the
statement when it runs, the statement's own results included; an `IF`'s or `WHILE`'s condition fails as its statement does
(observed: `A_view_or_inline_function_over_a_rowset_the_level_lacks_is_refused_and_any_other_module_fails_when_it_reaches_it`,
`Where_a_rowset_and_a_derived_table_are_refused_the_server_reports_one_first`). The server looks for the name then as
it does for any other, so a function of the project's that it finds is read in its place, and nothing is refused (observed:
`A_rowset_the_level_lacks_is_found_as_the_project_s_function_of_its_name`; [decision 0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)). In a view or inline function, a rowset function is
read with its own columns when the warning's rule asks whether everything the definition names is the project's, since one the
level lacks is a refusal in its place; elsewhere it counts as a name that may be missing, as it defers its statement. One the
level has is there, so whatever else refuses a procedure that reads it is warned of (observed:
`What_refuses_a_statement_that_reads_a_rowset_function_the_level_has_is_said`).
[Decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md) made the call
unknown; this makes the view unknown and warned of, and ends a call at the statement.

**A call of an `xml` value's method** names nothing that may be missing where the server surely takes it, so whatever else refuses its module is warned of (`XmlMethodReads`;
observed: `XmlMethodCallObservationTests`). Counted as a name that may be missing, one call would keep every other refusal in its module quiet.

- *What counts as there:* `value`, `exist`, `query` and `nodes` in lower case, with literal arguments, on `xml` that surely has no schema collection. That is a variable or parameter
  so declared, a conversion to it, what `query()` gives, a table's column written with its source's name or in brackets, `(x).value(…)`,
  or a node of `nodes()` over one of these. The nearest source of that name decides, and
  must have the column. The path is of a closed list of forms (`UntypedXmlPath`), since any other may have an XQuery error of its own.
- *It may be a function's.* The server also reads `g.x.value(…)` as the function `value` in the schema `x` of a database `g`. Where there is one, it refuses the call over an `xml` column
  as ambiguous (327), in the call's place among the other errors. The module is refused either way, so the warning stands, and only its number is in doubt: a refusal the server comes to after
  such a call says "error 206, unless it finds another error first" (`PlacedRefusal.MayBe`,
  [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)), a view's or inline function's own columns (4506, 4511, 4514, 8158) among them, since they come after its whole query. One it comes to before stays plain. A variable, an expression, a column in brackets and a `nodes()`
  with its column list are never a function's.
- *What stays unsure, because a function there is what the server calls:* a method of a column that isn't `xml`, a name in another case, such as `VALUE`, and a source whose name a
  nearer one without the column hides. So neither 258 nor 227 is said of `g.x`.
- *What else stays unsure:* a column written alone, `x.value(…)`, which may be a function in the schema `x`; `xml` with a schema collection, where a path as simple as `/a[2]` is refused
  (9314); a column of a view, derived table, CTE, table variable or temporary table, whose 327 comes only when it runs; any body that makes, alters or drops a table;
  and a method of any other type.
- *What the server surely refuses the call itself for* names nothing that may be missing either, and is warned of by its own error
  ([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A node's column that anything but a method reads stays unsure (493, or 525 in a conversion), one that a
  star selects among them.
- *What the call gives has its type:* what `value()` names, a `bit` for `exist()` and `xml` for `query()`. So what the server refuses for that type is said as it is of a column: 8117 for
  `MAX` of an `exist()`, or 206 for an `int` beside a date (`OperandTypes`; observed: `OperandTypeObservationTests`).
- `QUOTED_IDENTIFIER` and `ANSI_NULLS` change nothing at CREATE: a module made with either off is created, and its call fails when it runs (1934).

**What follows from it.**

- `Binder.Refused` (Semantics) gives a definition's first refusal in that order, and whether it is sure. Its checks are
  `ModuleRefusal.OfDerived` and `ModuleRefusal.OfValues`, beside the check for a CTE named twice (239) and a view's `ModuleRefusal.OfColumns`. Each derived table is bound
  on its own with the statement's CTEs and the body's declarations in force, and only its names count; one whose names aren't
  known (a star that can't be expanded there, a pseudo-column whose name the model doesn't record, and `IDENTITYCOL` or
  `ROWGUIDCOL`, which the server names after the column it reads) says nothing. Nor does one with an empty alias, `AS ''`,
  which the server refuses with an error of its own (1038). A query that ends in `FOR XML` or `FOR JSON` is one column without a
  name, whatever its select list holds, so a list of one name creates it and no list is refused (8155); parentheses around
  the query change nothing (`BoundQuery.RelationNames`, `ForClauses`). `FOR BROWSE` there is refused as the text is parsed (176,
  [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A `FOR XML` or `FOR JSON` on a query of a set operation is refused as the text is parsed (1086,
  `SetOperationFor`), in a subquery and as a view's or inline function's own query too, unless an `INTERSECT` stands beside that query: the clause is then that query's alone, and the set
  operation's names are its first query's. `FOR JSON`'s names are checked first, at the query (`ModuleRefusal.OfJson`,
  [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A name twice is shown as the server names it, its trailing spaces kept (observed: `Identitycol_and_rowguidcol_in_a_derived_table_are_named_after_their_column`,
  `A_derived_table_s_names_are_refused_as_written`).
- Sure is decision 0225's rule: everything the definition names is the project's. A multi-statement function's `RETURNS`
  table is declared outside its body, and its columns count among the names the function gives, so writing it by its column list
  names nothing missing. It is conservative here too: a
  procedure whose missing name doesn't defer the statement is refused all the same, but haruspex doesn't tell where each name
  stands, so it isn't warned of. One kind of name is told apart: a scalar function that another statement calls. The server gives the error of a variable
  set beside a column it can't hold, or of a column named twice, whether the function is there, is missing or is called wrongly (observed:
  `A_refused_assignment_is_refused_whether_or_not_a_function_another_statement_calls_is_there`). So that is warned of
  (`ModuleRefusal.OverMissingFunctions`), unless the write itself calls a function, or a table variable's declaration does, or a CTE or a
  `MERGE` before the write does: the server refuses a wrong call there (8144, 313, 206) and then gives no later error.
- `Walker.RefusalsAtCreate` (Inference) finds what refuses a body among its writes and places each in that order
  (`PlacedRefusal`). A temporary table's refused `SET` is still a call that fails when it reaches it, with no warning.
  Nothing inside a `SET` the server doesn't read is checked ([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)).
- `Typer.NotFound` (Inference) finds each rowset function the level doesn't have. `ModuleRefusals` places each in a view's or
  inline function's order, and the walk ends a call at a statement that holds one (`Walker.Statement`).
- `ModuleRefusals` (Inference) puts the level's refusal and a `MERGE`'s 10723 first, and every reader asks it: `RefusedObjects` for the warning, the
  reader of a view, an inline or multi-statement function (`Typer.NotCreated`), a scalar function (`FunctionSummaries`), a
  procedure (`ProcedureCalls`), a query file (`QueryFiles`) and a write whose trigger it refuses (`FiredTriggers`).
- Where it isn't sure, a view or inline function "cannot be created either way", and any other module "either refuses to
  create ... or creates it and fails when it reaches the statement at ...". This closes decision 0225's last gap: a procedure or
  function whose `WITH` names a CTE twice over a missing table was said to be one that cannot be created.

**Left out.**

- **An implicit conversion the server doesn't make**, such as `varchar` to `varbinary` (257), and a CTE the statement doesn't read,
  which it refuses in some forms (422): [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) adds them.
- **The operator refusals** (402, 206, 8117): [decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) adds them.
- **A collation that only may take two names for one** keeps decision 0220's rule: the relation is listed as a database that
  tells them apart reads it, and nothing is refused.

**Alternatives.**

- *Order by the text.* Simple, but the server checks a query's `FROM` before its select list, so the warning would sometimes
  name an error the server never gives.
- *Tell a deferred statement from one that isn't.* True to the server, and it would warn of more procedures, but it needs the
  binding order of every name; a warning is not worth a claim that may be untrue.
