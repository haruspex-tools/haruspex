# A column SQL Server can't find is a warning where it reaches no output, worded by when the server refuses it

**Date:** 18 Dec 2026

**Decision.** A column that SQL Server can't find, named where it reaches no output (a `WHERE`, an `ORDER BY`, an `UPDATE`, a
variable never read and the rest), is a warning, HAR2110, at the column. The message says when the server refuses it, as
observed: at CREATE, for a view or an inline function, and for any module whose statement names only objects that are there;
when the statement runs, for a column of a temporary table the module or its caller creates, naming the caller; and at CREATE
or when the statement runs, where the statement also names an object that may not be there when the module is created. A query
file is refused before any of it runs, or when the deferred statement runs. The warning is given only where the server surely
refuses the name, over sources whose columns are surely known; elsewhere nothing is said. A column that reaches the output is an
unknown ([decision 0223](0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md)) and isn't warned of again;
a second such column in the same expression, which no unknown names, is warned of.

A query file that the server only parses gets no warning (`FileSettings`; observed: `QueryFileRefusalObservationTests`). After a `SET PARSEONLY ON`, wherever it
stands in the file, even in a branch that never runs, the call succeeds and returns nothing. `SET NOEXEC` and `SET FMTONLY` change nothing: the server compiles the
whole file first and refuses it.

An object is *there* when the server has surely created it, not merely when the project defines it:

- A table of the project is there only where SQL Server surely creates it, by the question HAR2109 asks
  ([decision 0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md)).
- A view or an inline function is there only if nothing haruspex finds says the server refuses it (no HAR2109, no column it
  can't find) and every object it names is there in turn, found by repeating the check over the modules until nothing more changes. Neither is ever deferred, so
  one that names an object that isn't there is refused itself (a view calling a function that isn't there: 4121, observed by
  `A_view_calling_a_function_not_there_before_the_column_is_refused_for_the_function`).
- A scalar or multi-statement function is there unless HAR2109 is given of it, its T-SQL body names a column (it isn't all read
  here, so any column counts), or something it names isn't surely there. That last says less than is so: such a function is
  created though a function or table it names isn't there, the name waiting until it runs. Observed by
  `A_function_naming_one_not_there_is_created_so_a_statement_calling_it_is_refused_at_create`: a scalar function calling a
  function that isn't there, a scalar function reading a table that isn't there, and a multi-statement function reading a
  table-valued function that isn't there are each created, and a statement calling one before a column the server can't find
  is refused at CREATE (207).
- Anything else is not surely there: a temporary table, a synonym (its target may differ), and an object the project doesn't
  define, in another database or not. A scalar or table-valued function that isn't there defers a statement met first as a
  table does (4121, 208). A type, an XML schema collection or a linked server that isn't there refuses the module for itself
  (243, 2715, 6314, 7202), and the column's error may not be given at all, so nothing is said in that module. A type the project
  has and the server may not have created is named beside the column, as either refuses the module. A sequence, or
  a procedure called by `EXEC`, that isn't there changes nothing: the column is refused at CREATE.
- An `UPDATE`'s or `DELETE`'s target that is an alias of its own `FROM` is the source of that alias, and names no object (observed by
  `A_target_that_is_an_alias_of_its_from_names_no_table`). So is one that is the own name of a source without an alias, whatever
  schema that is in: `DELETE t FROM s.t` (observed by `A_target_that_is_a_source_s_own_name_is_that_source`). An alias inside a subquery isn't one, and a `MERGE`'s target is always a table's name.
- At a compatibility level the project declares, a built-in rowset function the level doesn't have is not there either: the
  server takes it for an object it can't find (208), deferring a statement where it comes first. A construct the level refuses
  with an error of its own (102, 195, 319, 10753, 10762) refuses the module for itself, as a type that isn't there does, so
  nothing is said in that module. Where no level is declared, neither applies
  ([decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)).

**Triggers** (27 Dec 2026). A trigger is checked where a statement haruspex reads may fire it, as a view is where a statement
reads it. The server binds its body as a procedure's, and `inserted` and `deleted` have the columns of its table or view; in a DDL
trigger they are tables that aren't there. All were observed (`A_trigger_of_any_kind_naming_a_column_its_table_lacks_is_refused_at_create`,
`Inserted_and_deleted_have_the_columns_of_the_triggers_table`,
`A_trigger_whose_statement_first_names_a_table_not_there_is_created_and_fails_when_it_fires`). The names are bound without
following the body, so all of it is checked, a statement after `RETURN` or a call too, but nothing is said over a temporary table,
whose columns only a walk knows. `UPDATE(column)` anywhere else, in a DDL trigger, a procedure or a function, refuses the module for
itself, and a missing column isn't reported, so nothing is said there (observed:
`Update_of_a_column_outside_a_triggers_table_refuses_the_module_for_itself`).

**After another refusal** (28 Dec 2026). The server stops at some errors and gives none after them: a variable set beside a column it can't hold (425, 426, 4187, 42204), any
error inside a CTE or a `MERGE`, and 109, 205 and 529. After a 264, and most others, it goes on and gives the column's 207 too (observed:
`Some_refusals_hide_the_error_of_a_later_column`). The warning says "error 207, unless it finds another error first" wherever haruspex finds a refusal of the module
at or before the column's statement (`ModuleRefusals`), or anywhere in it where that statement may wait until it runs, since the server then passes over it. It does so without telling the two kinds apart: which errors end the check is observed for some only, and the sentence is true of both.
HAR2109 doesn't name the other refusal there, as it is given only where every name is there.
A refusal haruspex doesn't look for isn't allowed for, so the 207 stands alone there though the server gives the other error: an `INSERT`'s count of values (109, 110, 120, 121), a variable
declared twice (134) and a function given the wrong number of arguments (174) are among them.

**A name in an `ORDER BY`** (1 Jan 2027). A name that the select list gives is the select list's column only where it is the whole of the expression, in parentheses or
after a plus sign or not: `r`, `(r)`, `((r)) DESC` and `+r`, with `TOP`, `DISTINCT` or a `UNION` too. Under a `COLLATE`, or in a longer expression such as `-(r)`, it is a column of a source, so the
server gives 207 where no source has it. What else is asked of a sort follows the same rule: `SELECT t.doc AS note … ORDER BY note COLLATE …` sorts by the table's `note`, and isn't refused for
`doc` being `xml` (305). Until then `(r)` and `+r` were warned of though the server creates them, and `r COLLATE …` wasn't (observed:
`A_query_is_sorted_by_a_name_of_its_select_list_only_where_it_stands_alone`).

**What an `UPDATE` sets** (27 Dec 2026). The server reads the `SET` only where the target can take the write. Through a view, an inline function or a CTE that
can't, a `DISTINCT` one for example, it creates the module and each call fails for the target (4403, 4406, 4426, 4427). Through a derived table
that can't, or a table read `FOR SYSTEM_TIME`, it refuses the module for that (4418, 4421, 4417). A column it can't find in the `SET` has no
part in either, so it is warned of only where the target surely can take the write, by the question HAR2109 asks (`WrittenColumns.ReadsSet`,
[decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). The rest of the statement is read whatever the target is. A temporary table is one the write can be made to, as the statement
runs. All of it was observed in `UnreadAssignmentObservationTests`, which also fails if one of these starts to be warned of. They are
refused, or fail as they run, for the column, and nothing is said:

- a `SET` through a view that is a `UNION ALL` or partitioned, or that an `INSTEAD OF UPDATE` trigger makes writable
- one through a synonym, which may stand for a view that can't take the write
- one through a CTE or a derived table of a temporary table, and one of a global temporary table, `##t`
- one that sets a column its view, function, CTE or derived table hasn't, which the server can't find either
- one of `inserted` or `deleted`, which the server refuses for that too (286)
- a name with no qualifier, or one two sources have, where the target is itself an inline function's call.

A name whose qualifier is a source that hasn't the column may still be found: SQL Server looks for a column by the qualifier next, in any source in scope,
and reads its property, so `g.STSrid` is right where `g` is one table's alias and another's `geometry` column. Nothing is said where such a column may be there: one of a
CLR type, of the server's or the project's, or of a type haruspex doesn't know (a computed column's, or a view's, a CTE's or a temporary table's). An `xml` column has no
properties, but the server refuses the name for that (227). The warning stays where the column's type surely has none, such as an `int`. A source whose columns aren't known might
have one of any name, and counting them all would lose most warnings beside a table outside the project. So such a source counts only where `geometry`,
`geography` or `hierarchyid` has a property of the name, or the project defines a CLR type. That takes it that no table outside the project has a column named like
another's alias, of a CLR type the project lacks. Where such a table has a `geometry` or `xml` column of that name, without the property, the warning is right that the
server refuses the module, but gives 207 where the server gives 6592 or 227. Observed in `BindingObservationTests.Properties.cs`.

**Context.** Decision 0223 counts an unknown only where a claim in the output rests on it, so a column the server can't find
in a `WHERE` printed nothing: every claim held, but the SQL can't run as written, and most such procedures are never created.
The typer bound only the columns whose values it reads, so the clauses it never reads for a value were never bound at all.
When the server refuses the SQL depends on deferred name resolution: it binds a statement's names in order (its CTEs, then FROM
left to right, WHERE, the select list, an INSERT's rows before its target), and the first name it can't find decides. A table
that isn't there defers the statement to when it runs; a column refuses the module at CREATE. Each statement is bound alone,
and a deferred one that never runs fails nothing.

**Alternatives.**

- *An unknown.* No claim rests on the column, so the count would fail `check` over output whose every claim holds (decision 0223).
- *One wording, "refused".* It would say nothing a reader can act on about a deployment: a procedure refused at CREATE stops it,
  one refused when a statement runs fails later, and only for some callers.
- *Modelling the binding order*, to say "at CREATE" or "when it runs" for a statement that also names a table which may not be
  there. It needs the server's order for every form of statement, each observed, and the table may be there after all, when it
  is outside the project. Saying both is true without it; the order is left for later.
- *Following a trigger's body as a procedure's.* A walk stops at a statement it doesn't model and never reaches what comes after
  `RETURN`, and it types results that nothing reads.
- *Checking every trigger of the project, as HAR2109 does.* HAR2110 is given of the bodies haruspex reads, and a view nothing
  reads isn't checked either.
- *Binding the skipped clauses by typing them.* Typing changes values and facts; a pass that binds only names changes no claim.

**Reason.** The warning tells the reader what the server does with SQL haruspex can see is wrong, without changing what is
claimed of the output, and it says no more than is certain: where the server's choice depends on what is there when the module
is created, it says so.

**In the code:** `NotFoundColumns` in `Haruspex.SqlServer.Inference`, fed by `Typer.Column`, by its own coverage pass from
`Typer.Query`, `Typer.Enter` and `Walker.Walk`, and by `FiredTriggers` with each trigger, whose names `Binder.WithChangedRows` gives, which finds the views and functions that may not be there;
`CreatedModules` for what is surely there; `Binder.TypesInDoubt`, `Unresolved.Refusal`, `MissingColumn.Owner`, `Binder.FromNamed`, `StatementNames.InBindingOrder`, `StatementNames.Refusing` and
`StatementNames.NamesColumn` in `Haruspex.SqlServer.Semantics`; `Typer.RefusedAtCreate` and `Typer.NotFoundAt` for a declared level; `RefusedObjects.Readable` for HAR2109's.
Tested by `ColumnNotFoundTests`, and observed in `tests/Haruspex.DifferentialTests/BindingObservationTests.ColumnsNotFound.cs`
and `BindingObservationTests.ColumnsNotFoundInTriggers.cs`, and in `UnreadAssignmentObservationTests`.
