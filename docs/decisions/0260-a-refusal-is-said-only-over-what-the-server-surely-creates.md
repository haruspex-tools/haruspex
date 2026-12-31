# A refusal is said only over what the server surely creates

**Date:** 26 Dec 2026

**Decision.** [HAR2110](../diagnostics/HAR2110.md) says that a missing column refuses its module at CREATE only where SQL Server surely creates every table,
view, function and type the statement rests on. It asks the question [HAR2109](../diagnostics/HAR2109.md) asks, `CreatedModules`, so the two can't
disagree about whether an object is there. Where the answer is no, it says what the server does either way.

**Context.** [Decision 0230](0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md) took every table and type of the
project to be there. But the server defers a statement whose table it refused, for two primary keys say, and creates the procedure, which fails
when it runs. HAR2110 said of it that "SQL Server refuses to create the procedure", which is untrue.

HAR2109 had the same fault over views and functions. It counted one as created unless haruspex found it refused, and the server refuses one for dozens of errors that
haruspex doesn't check: 90 of those tried, from a call with too many arguments (174) to a recursive CTE of two types (240).

**What counts as created.** As [decision 0236](0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md) does with a table, a list says what is accepted, and any
other form is a doubt.

- A view or inline function counts where its query, its expressions and its options are all of forms seen to be created (`AcceptedQueries`, `AcceptedQuery`,
  `AcceptedExpressions`), everything it names is surely there, its strings that meet have one collation, its schema is there, its name is free and its script surely leaves it.
- One collation is wanted only of strings that can meet, so a view that lists two columns of two collations counts ([decision 0304](0304-a-claim-covers-only-the-strings-calls-and-names-that-meet.md)).
- Columns that take the database's collation have one between them, whatever it is, so a view that reads them counts where the settings name no `collation` too. One that meets
  a column with a `COLLATE` of its own is a doubt.
- Views and inline functions more than 32 deep in each other don't count. The server creates 33 and more, but refuses a procedure over them for their number (217).
- A name that the server takes only in brackets, `regexp_like` at 170 or one with a character past U+FFFF, is a doubt, in brackets or not where the text isn't at hand.
- A scalar or multi-statement function never counts. Its body holds statements, and what each may not do in a function (443, 444, 455) would be a list of its own.
  It costs true warnings, of which nothing is said now: a string without a collation given to a scalar function's parameter (456, 457, 4191), and a value of a type
  that the parameter of either can't take (206, 257), and what either gives beside a value an operator can't take with it (206, 402, 8117).
- A view that combines binary columns with `UNION` is created by the server but isn't on the list. A write through it that is refused for an error of its own was warned of, and nothing is said of it now.
- The forms are run on a server at 100, 160 and 170, and views and inline functions made at random of them at 100 and 170, from a seed that a failure names (`RefusedQueryObservationTests`). One that
  haruspex is sure of and the server refuses fails the test.

**What follows from it.**

| What the server may not have created | What HAR2110 says of a module that also has the missing column |
|---|---|
| A table, view or function that a statement names | Refused at CREATE, or when the statement runs |
| The same, in a view or an inline function | Refused at CREATE, for the column or for that |
| A type the module names, in a declaration or in any statement | Refused at CREATE, for the column or for that |
| A type, and a table beside it in a statement that can wait | Nothing: the module may be refused for the type, or created to fail |

All were observed (`A_statement_that_first_names_a_table_the_server_refused_is_deferred`,
`A_module_may_be_refused_for_what_the_server_did_not_create_before_the_column`).

Each object in doubt is named, not only the first the server binds. The first may be sound, of a form that isn't on the list, and a later one what
the server refused (`Any_of_several_names_the_server_did_not_create_may_decide`).

**Tables, types and sequences of the project.** They get HAR2109 too, for an error of their own definition. A list of what is accepted can't name an error, so this is a second list,
of faults (`RefusedTable`, `RefusedType`), each observed.

- The server goes through a table in stages, not in the text's order, so which of two faults it reports depends on their stages. The stages were
  taken from the 51 faults in `TableFaults`, in every pair one table can have, and `Of_two_faults_of_a_table_the_server_reports_the_one_listed_and_each_refuses_what_holds_it` holds them.
- A stage that may hold a fault that isn't modelled ends the search. A length past its range is one (131), as it comes before all the others.
- So does a computed column, `CHECK` or `DEFAULT` that isn't on the list of accepted forms and has no refusal known. Many are refused as the text is parsed, before every stage (`LEN(a, a)`, 174), so a
  table with one is warned of only for another expression's fault. It costs true warnings beside a sound expression of a form that isn't listed, a call of a scalar function being one.
- The schema is looked for (2760) before anything a sequence says and most of what an alias type does, and in a table before its row's size, the columns an index includes, its keys' sizes and its foreign keys. Where the project doesn't
  create the schema, those are left unsaid.
- A type the project lacks (2715), a foreign key to a table it lacks (1767) and a name that is taken (2714) are left unsaid: the fix is in another file, or the
  object may be created elsewhere, as [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) has it for a view over a refused one.
- A table variable, and the table a function returns, is made before any name is resolved, so its fault refuses the module over a missing table too.
- A module that names a refused type is refused as well, so what it gives is unknown (`refused`), and only the type is warned of. SQL Server looks for the type of a parameter,
  a variable, a table variable's column or a function's result before anything else (2715), so a missing table doesn't make that module wait. It looks for a `CAST`'s with
  its statement (243), which waits where a table is missing, so that one counts only where everything else the module names is surely there, and not in a `SET` or an `OUTPUT` through what takes no write, which the server doesn't read. The types of a table the module
  creates, a temporary one too, and of `RESULT SETS` refuse nothing until they are reached. All were observed (`A_module_that_names_a_refused_type_is_refused_where_haruspex_says_so`).
- The columns of a refused table still type what reads it. The table's warning is what says that the project can't be deployed.

**What it costs.** `CreatedModules` answers no wherever a form isn't on its list ([decision 0236](0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md)), so the
longer message is also given over some sound tables and views, and over every scalar or multi-statement function. It is still true of them. A module with an error of its own over
any of these loses the HAR2109 warning. It stays unknown to its readers, whose reason says that the server either refuses it or creates it and it fails.
In the public projects counted, 94 of 184 views and 4 of 51 inline functions are of a listed form, and 69 and 3 of them are over tables and schemas that are sure too. No
warning those projects have today is taken away.

**Alternatives.**

- *Look only for tables and views that are surely refused.* Each reason to refuse one that isn't looked for would leave an untrue warning.
- *Count no view or function at all.* It needs no list, but takes the warning from every module over a plain view.
- *Say nothing over an object in doubt.* The column is missing whatever the server made of the table, and the reader should hear of it.

**Amended** (27 Dec 2026). A query with `OFFSET` and a view `WITH CHECK OPTION` were left off the list at first, which took the warning from a write through such a view that SQL Server refuses.
Both are on it now. The server was seen to create a view `WITH CHECK OPTION` over every query tried that it creates without, one with `TOP`, an aggregate or `UNION` too. `OFFSET` and `FETCH` count where each is
a whole number that an `int` holds, written out: a `TOP` beside them (10741), a number below zero (10742) and a `FETCH` of no rows (10744) are refused. The counts above were made before this.
But the server writes through no view `WITH CHECK OPTION` that has a `TOP` or an `OFFSET` in it, in a subquery or in a view or function it reads. It creates the module without reading what the write stores,
and each call fails (4427), so no warning is given of that (`WrittenColumns`; observed: `RefusedWriteObservationTests`).

**In the code:** `NotFoundColumns`, `CreatedModules`, `AcceptedQueries` and `DefinitionRefusals` in `Haruspex.SqlServer.Inference`, and `Binder.TypesInDoubt`, `Binder.RefusedForADeclaredType`, `RefusedTable` and `RefusedType` in `Haruspex.SqlServer.Semantics`.
Tested by `ColumnNotFoundTests` and `RefusedObjectTests`, and observed in `RefusedQueryObservationTests`, `RefusedTableObservationTests`, `RefusedTypeObservationTests` and `tests/Haruspex.DifferentialTests/BindingObservationTests.ColumnsNotFound.cs`.
