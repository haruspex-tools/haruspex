# A refusal is said only over what the server surely creates

**Date:** 26 Dec 2026

**Decision.** [HAR2110](../diagnostics/HAR2110.md) says that a missing column refuses its module at CREATE only where SQL Server surely creates every table,
view, function and type the statement rests on. It asks the question [HAR2109](../diagnostics/HAR2109.md) asks, `CreatedModules`, so the two can't
disagree about whether an object is there. Where the answer is no, it says what the server does either way.

**Context.** [Decision 0230](0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md) took every table and type of the
project to be there. But the server defers a statement whose table it refused, for two primary keys say, and creates the procedure, which fails
when it runs. HAR2110 said of it that "SQL Server refuses to create the procedure", which is untrue.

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

**What it costs.** `CreatedModules` answers no wherever a form isn't on its list ([decision 0236](0236-a-warning-over-a-table-needs-the-server-to-surely-create-it.md)), so the
longer message is also given over some sound tables. It is still true of them. A scalar or multi-statement function that names something that
isn't there is created all the same, and gets the longer message too.

**Alternatives.**

- *Look only for tables that are surely refused.* Each reason to refuse a table that isn't looked for would leave an untrue warning.
- *Say nothing over an object in doubt.* The column is missing whatever the server made of the table, and the reader should hear of it.

**In the code:** `NotFoundColumns` and `CreatedModules` in `Haruspex.SqlServer.Inference`, and `Binder.TypesInDoubt` in `Haruspex.SqlServer.Semantics`.
Tested by `ColumnNotFoundTests`, and observed in `tests/Haruspex.DifferentialTests/BindingObservationTests.ColumnsNotFound.cs`.
