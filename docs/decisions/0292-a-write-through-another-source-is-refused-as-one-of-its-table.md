# A write through another source is refused as one of its table

**Date:** 30 Dec 2026

**Decision.** `UPDATE dbo.some_view SET d += 1` is said to be refused where the server refuses it on the table that `d` is a column of. The same goes for a write through an inline function, a CTE or a derived
table, and for a `MERGE`. The type compared is that of the table's own column, found as [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) finds the column a value is stored in.

**Context.** [Decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) refuses a module for an operator that doesn't take its operands' types. For a compound assignment to a column it did so only where
the write named the table itself. Through a view the module was typed, though the server creates no such procedure.

**A variable set beside a column it can't hold,** `SET @v = c = e` (425, 426, 549), is refused as on the table where the column is a table's own (observed: `RefusedVariableBesideColumnObservationTests`). The server finds it before anything else
that is wrong in the `SET`, wherever the clause stands, so the message names it first, on a table too. It finds it even where it reads nothing else of the `SET`, as in one that writes columns of two tables. What the variable
holds after such a write that is taken stays unknown.

**A `MERGE`'s `INSERT` that names a column twice** (264) is refused for the names alone, whatever the column is: an expression's, or one behind a `DISTINCT`, a `GROUP BY` or a `UNION ALL` (observed:
`A_merge_s_insert_that_names_a_column_twice_is_refused_by_the_names_alone`). It is said where each name is surely one of the source's, and there are as many values as names. What refuses a CTE itself comes first. Nothing is said of
a recursive CTE, which can't be written (4417), or where an identity column is listed, which a table variable refuses first (1077).

**A compound assignment.** The server gives the error it gives on the table (observed: `RefusedColumnOperatorObservationTests`, with columns of nine types, five operators and eight values, through eleven sources and on the table, at
100, 160 and 170). Each clause of a `SET` is looked at by itself, since a `MERGE` that writes columns of two tables is refused for the operator all the same. What an `UPDATE` sets is still read only where the server reads it.

**Where nothing is said.**

- A column that is an expression's or has a `COLLATE` in the view. The server doesn't read what an `UPDATE` gives one. A `MERGE`'s may be refused (206), and is typed.
- A source that takes no write, such as a `DISTINCT`.
- A variable beside a column written with a name that isn't the target's, such as another source's. The server refuses the module for that (107), on a table too.
- A variable beside a column of the history (`FOR SYSTEM_TIME`), which a table may not have (13544).
- A variable beside a column of either kind. The server refuses it as on the table (425), and the module is typed, since haruspex follows a written column to its table only where it takes the write.
- A variable beside a computed column, whose type haruspex doesn't work out here. The server compares the two as beside any other column (425, 426), on a table too.
- A synonym, by [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md): the module is unknown, without a warning.
- A view over a `UNION ALL`. A compound assignment through one wasn't observed.

After a variable beside a column that the server may refuse for one of these, a later error is still said, and the server may give the variable's first
([decision 0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md)).

**Left out.**

- An `INSTEAD OF` trigger that is disabled. The server then refuses a write that stores one column by two names, but a procedure created while the trigger was on stays, and nothing in the source says which came first.
- A `SET` that changes a column with `.WRITE` and sets it as well (264). The module is unknown, without a warning, since `WRITE` may be a method of a CLR type.
- `.WRITE` on a column whose type has none, beside a clause that sets it (258).

**A column of type `rowversion`** takes no value (272), but the server gives the operator's error first, where there is one. So the message is that of any other column.
