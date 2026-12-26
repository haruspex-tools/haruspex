# Strings whose collations conflict refuse their module

**Date:** 26 Dec 2026

**Decision.** Where SQL Server compares two strings of different collations (468), or combines them into one (457), and neither gives way, it
refuses the whole module when it is created. So each string's collation is followed, with how firmly it holds to it, and the
module is said to be refused, as [decision 0233](0233-an-operator-the-server-refuses-refuses-its-module.md) does for an operator. Nothing is said where either
collation isn't known.

**Context.** `SELECT … WHERE t.a = s.b` over columns of two collations was typed, though the server creates no such procedure. A database moved from an
older server often has both: the database's collation on some columns, and another on the rest.

**How firmly a string holds** (`CollationStrength`, observed: `RefusedCollationObservationTests`). SQL Server gives each string one of four:

- **Default:** a literal, a variable, a parameter, what a scalar function returns, a cast of a number or a date, and what a function gives that takes
  no string, such as `DB_NAME`. It takes the other string's collation.
- **Column:** a column, and what most functions make of one. A column of a view or a table-valued function is always this, though its query gives it a
  literal, and then its collation is the database's.
- **Explicit:** what a `COLLATE` names. It wins over a column's.
- **None:** a string made of two columns whose collations differ, where the server allows it.

Two explicit collations that differ are refused with 468 wherever they meet. Two columns' are refused with 468 where the strings are compared: a comparison, `LIKE`, `IN`,
`NULLIF`, `UNION`, `EXCEPT`, `INTERSECT`, and functions that look for one string in another, such as `REPLACE`. Where they are combined, by `+`,
`CASE`, `COALESCE`, `IIF`, `CHOOSE`, `UNION ALL` or a `VALUES` list, they are refused with 457 if neither is national. If one is, the server makes a string without a
collation. `CONCAT` and `CONCAT_WS` make one whether or not either is national.

**`_UTF8`.** Two collations that differ in `_UTF8` alone are taken for one where some of the strings that meet are national, but not everywhere: `REPLACE(t.u, t.v, N'x')` is
accepted, and `t.u IN (t.v, N'x')` refused. `QUOTENAME`, `STRING_ESCAPE`, `JSON_QUERY` and `JSON_MODIFY` never take two such for different. A cast to `varchar` doesn't bring the difference back where the string was national. So such a pair is said to
conflict only where no string it meets with is national, and neither was cast from one.

**A chain of set operations** is combined at once, as its types are (`QueryChain`), so one `COLLATE` in any of its queries decides for all. What a `UNION` gives is what its queries combine to. An
`EXCEPT` or an `INTERSECT` gives the string of its first query, as firm as it was where the operation settled on the collation that string has: after `SELECT 'x' EXCEPT SELECT t.d`, where `d` has the
database's collation, a `UNION` with a column of another is accepted. Where the operation settled on another collation, or made the string national or a `max`, the string is converted, and is as firm as what decided.

**Where nothing is said.** The database's collation isn't known, for a string that has it, though two collations that are named still conflict; a collation SQL Server 2025
doesn't have; a function that wasn't observed; and a column of the server's own views, of `OPENJSON`, `STRING_SPLIT`, `PIVOT` or `UNPIVOT`.

**The message names where the database's collation comes from** when it is one of the two: the config file or the project. A wrong entry in
either would give a warning for every module that compares such a column, and the reader would otherwise look for the fault in the SQL.

**Left out.**

- **A `JSON_VALUE` of a value whose exact type isn't known**, such as `REPLACE`'s, over a path of another collation. The server gives 457 unless the value is national or of a `max` type.
- **An `EXCEPT` or an `INTERSECT` whose first query gives `NULL`.** The server converts it, as it doesn't a literal, so it is as firm as what decided. A `NULL`'s type isn't followed here, and the result is taken as unknown.
- **Two collations that differ in `_UTF8` alone, with a national string among those that meet.** `UNION` and `GREATEST` refuse them (468), and `COALESCE`, `CONCAT` and `UNION ALL`
  make a string without a collation (451).
- **A string without a collation** (451, 4191, 446, 456). `CONCAT(t.a, t.k)` makes one, and `t.a + t.n` with one of the two national. The server refuses the module
  for most of what reads such a string, a select list included, by an error that depends on the reader. The module is still typed. Where it holds a conflict after such a reader, the
  warning names the conflict, and the server the reader's error. The module is refused either way.
- **A query with a window function in its `WHERE`, its `HAVING` or an `ON`, and a write with one.** The server refuses it for that (4108) or for the conflict, whichever stands first, so no collation in it is said to conflict.
- **Which error comes first in an `IN` list or a simple `CASE`** that holds two, where a value read before the conflict is more than a column, a literal or a variable. The warning may
  name another of them than the server does. The module is refused either way.
- **A temporary table's column with a `COLLATE` of its own.** The server binds the statement when it runs, so the module is created and
  the statement fails then (468). Its result is typed.
- **A warning for a table** whose own computed column, `CHECK` or `DEFAULT` holds a conflict. The server refuses the table, and
  [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md) gives a table no warning. What reads it isn't said to be refused either, since a procedure over a
  table that isn't there is created. A table variable's refuses its module.

**Alternatives.**

- *Put the collation in `OperandType`.* Many checks compare two of those to see whether two types are one, and few need a collation. Two types that are one
  would stop being equal.
- *Warn only where both collations are named.* The database's is the one that most often conflicts, and where it comes from the config file the message
  says so.
