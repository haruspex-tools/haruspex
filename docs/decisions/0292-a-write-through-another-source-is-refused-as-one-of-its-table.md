# A write through another source is refused as one of its table

**Date:** 30 Dec 2026

**Decision.** `UPDATE dbo.some_view SET d += 1` is said to be refused where the server refuses it on the table that `d` is a column of. The same goes for a write through an inline function, a CTE or a derived
table, and for a `MERGE`. The type compared is that of the table's own column, found as [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) finds the column a value is stored in.

**Context.** [Decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) refuses a module for an operator that doesn't take its operands' types. For a compound assignment to a column it did so only where
the write named the table itself. Through a view the module was typed, though the server creates no such procedure.

**A compound assignment.** The server gives the error it gives on the table (observed: `RefusedColumnOperatorObservationTests`, with columns of nine types, five operators and eight values, through eleven sources and on the table, at
100, 160 and 170). Each clause of a `SET` is looked at by itself, since a `MERGE` that writes columns of two tables is refused for the operator all the same. What an `UPDATE` sets is still read only where the server reads it.

**Where nothing is said.**

- A column that is an expression's or has a `COLLATE` in the view. An `UPDATE`'s isn't read. A `MERGE`'s may be refused (206), and is typed.
- A source that takes no write, such as a `DISTINCT`.
- A synonym, by [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md): the module is unknown, without a warning.
- A view over a `UNION ALL`. A compound assignment through one wasn't observed.

**A column of type `rowversion`** takes no value (272), but the server gives the operator's error first, where there is one. So the message is that of any other column.
