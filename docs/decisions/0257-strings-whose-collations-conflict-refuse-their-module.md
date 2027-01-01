# Strings whose collations conflict refuse their module

**Date:** 26 Dec 2026

**Decision.** Where SQL Server compares two strings of different collations (468), or combines them into one (457), and neither gives way, it
refuses the whole module when it is created. Where it makes a string without a collation of the two instead, it refuses the module for most of what reads that
string (451, 4191, 446, 456). So each string's collation is followed, with how firmly it holds to it, and the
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

**A `text` or an `ntext` can't be a string without a collation**, so where what those make of the strings is one, they are refused where they meet: with 4189 if any is an
`ntext`, and with 457 otherwise. This is so whatever reads the value, and if nothing does (observed: `RefusedCollationObservationTests`). Before, haruspex named the error
of what reads it, such as 451 for a column of the result, and said nothing where nothing read it.

**What reads a string without a collation** decides the error, or whether there is one:

- **4191** where it is compared, as an `IS NULL` does too, or given to a function that reads its characters: `UPPER`, `LEN`, `REPLACE`, `MAX` and others.
- **446** where it is made `varchar` or `text`, counted with `DISTINCT` or given to `CHECKSUM`, and for a `SELECT DISTINCT` that has it.
- **4189** where it is made `ntext`.
- **456** where one that isn't national is combined, set in a variable or given to a function that converts it, and **457** where a `varchar` string
  comes first and none is national: `CONCAT(t.a, t.k) + 'x'` is refused with 456, and `'x' + CONCAT(t.a, t.k)` with 457.
  After another string beside a `text` it is 457 too, national or not, and beside an `ntext` 4189. With a `COLLATE` or a number among them it is 456.
- **451** for a string the statement returns, sorts by or groups by. The server gives it last, after any other error in the statement.
- **None** for `COUNT`, `DATALENGTH`, `HASHBYTES`, a cast to a number or a date, and a column that nothing reads. A national one also takes the collation of a `COLLATE`
  beside it, and may be stored.

Beside a value that is no string, or set in a variable of its type, one that isn't national is refused only where that type needs its collation: the integer types, `float`, `real`, `money`, `smallmoney` and
`uniqueidentifier` do, and a date, a time, `bit` and `decimal` don't.

A function that wasn't observed with such a string gives nothing that is known, and nothing is said of it.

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
- **Some readers of a string without a collation, which the server refuses:** what an `INSERT`, an `UPDATE` or a `MERGE` stores and an `OUTPUT` returns; what a window sorts or is divided by; `STRING_SPLIT`; `MAX` or `MIN` over a window; an
  `INTERSECT` or an `EXCEPT` beside a `COLLATE` or a number; a `UNION` whose first query doesn't give it, where the first error depends on more than was observed; and a `CASE` of two columns that
  conflict before it. The module is still typed.
- **What comes before a late error.** The server gives 451 after every other error in the statement, 446 for a `SELECT DISTINCT` after every other in its query, and 4191 or 5335 for an `INTERSECT`,
  an `EXCEPT` or a `UNION` after every other in its queries. One haruspex doesn't look for may be among them, and then the server gives that one first ([decision 0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md)). Such an error is a function given too many arguments (174) or a column
  that two sources have (209). The module is refused either way.
- **A statement with a `$PARTITION`** gets no 451, since the server creates the module where that function isn't there.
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

**Amended** (27 Dec 2026, [decision 0258](0258-a-column-that-is-only-null-is-the-null-literal-to-what-reads-it.md)). A value meets another's collation only where its type is known to be a string's.
What it is made of, or the name of the function that gives it, says which collation it has, and no longer that it is a string. Beside two strings, an `int` makes an `int` of them and nothing conflicts, and
a `json` makes a `json`, so taking either for a string had modules said to be refused that the server creates, for each of the errors here. It happened for a column that is only `NULL`, which SQL Server
makes an `int` once a view, an inline function or a scalar subquery gives it a type or a number meets it, as in `ISNULL(d.n, 5)`; for `JSON_ARRAY(1 RETURNING json)`; and for `JSON_ARRAY` over a `json`.

- **Where the type is known, it has the last word.** A number, a date, a `bit` or a `uniqueidentifier` has no collation, and an `xml`, a `varbinary` or a `sql_variant` leaves the whole expression out of
  the check (observed, for each type: `What_is_no_string_or_has_no_known_type_beside_two_collations_refuses_no_module_the_server_takes`). A column that is still only `NULL`, or two of them added, counts for
  nothing, as the literal does (observed: `A_column_that_is_only_null_beside_two_collations_refuses_no_module_the_server_takes`).
- **Where it isn't known, a function on one list gives a string:** `OperandCollations.GiveText`, 32 functions such as `CONCAT`, `REPLACE` and `QUOTENAME`. The list comes from the server and not from what
  the functions are documented to give. Each call in a sweep, with a value of each type for each argument in turn and with each clause, was made a view at levels 100, 130, 160 and 170, and every one the
  server took has a column of a string type (observed: `A_function_said_to_give_a_string_whatever_it_is_given_gives_nothing_else`). A function that takes values of few kinds, as
  `STRING_ESCAPE`, or no argument, as `HOST_NAME`, isn't on it.
- **Anything else of unknown type leaves the whole expression out.** Nothing is said of what it meets.

The sweep also sets each call beside two strings that conflict, for every function whose collation is followed, and no module that the server creates is said to be refused
(observed: `Nothing_said_to_conflict_as_a_string_is_something_else_to_the_server`).

No longer warned of, though the server refuses the module:

- what a function gives whose type isn't known here and that isn't on the list: `JSON_VALUE`, `JSON_QUERY`, `JSON_MODIFY`, `STRING_ESCAPE`, `CHOOSE`, and `LAG` and `LEAD`;
- what a function on the list gives where a `+`, a `CASE`, an `ISNULL`, a scalar subquery, a derived table or a common table expression gives it on, as in `CONCAT(t.a, 'x') + t.b`. The type of the whole isn't
  known, though that of the call is.

Of the statements of `A_module_is_refused_for_the_collations_of_two_strings_as_haruspex_warns`, 10,664 are warned of at level 170, and each of the tests has a floor so that the silence doesn't spread unseen.
