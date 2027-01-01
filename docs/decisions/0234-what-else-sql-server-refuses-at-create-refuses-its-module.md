# What else SQL Server refuses at CREATE refuses its module

**Date:** 21 Dec 2026

**Decision.** A module whose text SQL Server refuses for a `WITH` that defines a CTE for a `SELECT` of values alone (422), or for a
`FOR BROWSE` anywhere but on a `SELECT` statement that returns its rows (176, 198, 171, 16907 and 114), never exists. Nor does one
that holds, as a value or a relation, a `FOR XML AUTO` or `FOR JSON AUTO` over no table (6800, 13600) or a `FOR JSON` with a column
without a name (13605) or of a `geography` or `geometry` (13604), a name that is no path (13603) or a key two columns share (13601); nor one that has the server convert a value
to a type it converts to only when asked (257) or not at all (206). What reads it is unknown and it gets
[HAR2109](../diagnostics/HAR2109.md), as
[decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) gives its others. The server refuses the
first two as it parses the text, so they are sure whatever the module names, in the text's order among the others found then. The
documents and conversions it checks as it binds, so they take their place in decision 0232's order and are sure by its rule.

**Context.** Each was typed: a procedure returned the row of a `SELECT` the server never compiles, a view its columns over a
derived table with a `FOR BROWSE`, and only the refused document was unknown beside a procedure's other columns. A value stored where it can't be was seen by
nothing, and `ISNULL(@n, @json)` was typed as its first argument. Observed on SQL
Server 2025 at compatibility 100, 160 and 170 (`RefusedParseObservationTests.cs`,
`RefusedDocumentObservationTests.cs`, `RefusedConversionObservationTests`).

**A `SELECT` of values alone.** Not reading the CTE isn't what refuses the statement: `WITH c AS (…) SELECT 5 AS z WHERE 1 = 1`
doesn't read it, and is created. The server refuses the statement (`Common table expression defined but not used`) when it needs no
query at all:

- it is a `SELECT` statement of its own, in parentheses or not, never an `INSERT`'s, a cursor's, a view's or an inline
  function's query;
- it has no clause but its select list and a `WINDOW`;
- no value in the list holds a subquery, an aggregate, a window function, `NEXT VALUE FOR`, or a call of a user's function or
  a type's method. `GROUPING` and `GROUPING_ID` don't count as aggregates. In a `SELECT` that sets variables a user's function
  or a method doesn't count either: `SELECT @n = dbo.f(1)` is refused and `SELECT dbo.f(1) AS z` is created.

`ConstantSelect` holds a list of the expressions and functions seen to be refused, and says nothing of a statement that holds any
other. `Each_function_needs_a_query_or_not_as_constant_select_says` calls every scalar function and aggregate in the
catalogue, and each is refused exactly where it says.

**`FOR BROWSE`.** The error depends on the place:

| Where it stands | Error |
|---|---|
| In a derived table, CTE or subquery, or on a view's or inline function's own query | 176 |
| After a statement's own set operation | 198 |
| On a `SELECT INTO` | 171 |
| On a cursor's query, a set operation included | 16907 |
| On a `SELECT` that sets a variable | 114 |

These are 2025's. SQL Server 2022, seen on 31 Dec 2026, gives 198 after the set operation of a cursor's query, and the warning names both
([decision 0298](0298-a-warning-names-the-error-of-each-version.md)).

On a `SELECT` statement that returns its rows it is taken. Parentheses around that query change nothing
when the clause follows them. Inside them it is a syntax error (156), as it is after parentheses anywhere else, and in an `INSERT`
the server gives 171 or 156. The parser haruspex reads with takes none of these, so the file is an error already.

**A minus before a literal.** `-'a'`, `-N'a'`, `-0x01`, and the ODBC literals `-{d '2020-01-01'}`, `-{ts '…'}` and `-{guid '…'}`, give 403 as the text is parsed, in parentheses or after a plus too, wherever they stand:
over a missing table, in a temporary table's definition, or after an operator that is refused as it is bound. Decision 0233 had it among the bound operators, so the
warning could name another error. Before `*`, `/` or `%` the sign is the product's, `-'2' * 3` being `-('2' * 3)`, and is taken. Before any other value of the type, a
literal with a `COLLATE` included, it is an operator that doesn't take its operand (8117), and so it is before an ODBC time, `{t '10:00:00'}` (`SignedLiteral`, `RefusedOperatorObservationTests`).

**A call by a name in brackets.** `[LEN]('a')` or `"LEN"('a')`, without a schema, is refused as the text is parsed, whatever has the name, over a missing table or beside any fault that is found later. The
warning named that later fault, or there was none. The server takes the name for a column's, so where a statement may end there the parenthesis starts another. The error depends on where the call stands (`BracketedCall`, observed: `A_call_by_a_name_in_brackets_is_refused_for_where_it_stands`):

| Where | Error |
|---|---|
| In a `PRINT` or a `DEFAULT` | 128 |
| In the first value of a condition, `WHERE 1 + [LEN]('a') = 1`, unless a parenthesis stands right before the condition or around the value | 4145 |
| In what a `MERGE` sets or puts out, outside a parenthesis or a `CASE` | 10713 |
| Where a statement may end, before a first argument that starts with a keyword, `SELECT [ISNULL](NULL, 1)` | 156, or 325 for `TRY_CONVERT` below 110 |
| Anywhere else, as in a parenthesis, a `CASE` or what a `BETWEEN` starts from, and anywhere in a view or inline function, whose query is its only statement | 102 |

Where a statement may end and the one argument is a subquery, the server may refuse nothing: `SELECT a FROM t WHERE a = [b]((SELECT 1))` is two statements to it. Nothing is warned of
then, and what the module gives is unknown. In a view or inline function no other statement may start, so there it is refused (102).

A table's own definition with such a call is still left unsaid (decision 0260).

**The order.** A minus before a literal counts where it ends, a call by a name in brackets where it starts, a `FOR BROWSE` where it stands, and a `SELECT` of values alone where its statement ends, since the server
finds it only once it has read the statement (observed: `An_unread_cte_or_for_browse_is_reported_in_the_text_s_order`). Another
error of the parse inside such a statement comes first; for one haruspex doesn't check, `PARSE` into a type it doesn't take (10761),
the warning names 422 and the module is refused all the same. So too for a `FOR BROWSE` after a set operation that sets a variable,
`SELECT @a = 1 UNION ALL SELECT 2 FOR BROWSE`: the server gives 141, which haruspex doesn't check, and the warning names 198.

**Documents.** Where a document is a subquery, a derived table, a CTE or a view's or inline function's own query, the server checks it
at `CREATE`:

- `AUTO` nests by the tables of its `FROM`, and is refused where there is none (6800 for XML, 13600 for JSON): no `FROM`, or only
  built-in rowset functions. A view, a derived table, `VALUES`, a CTE, a table variable and a function of the project are tables.
- `FOR JSON` gives each column a key, so each needs a name (13605). `PATH` splits a name at its dots: an empty part is refused
  (13603), and so is a key that two columns share, or that nests beside columns of another object (13601), compared exactly
  whatever the collation. `AUTO` takes a name twice, and a dotted one as it is.
- A `geography` or `geometry` column is refused (13604), by `PATH` and `AUTO` alike
  ([decision 0301](0301-a-value-of-a-clr-type-keeps-its-type.md) says what is known to be one).
- They come in that order: the first column that has no name or is spatial, then the first of 13603 and 13601 in the columns' order, all after what the query holds and
  before its relation's own columns. What the query compares is among what it holds, so a `DISTINCT` of a `geography` is refused for that (421). Before a name's error, a column whose type isn't known may be refused for its type, and the warning says so.
- Where an `INSERT` lists its columns, how many values its `SELECT` gives is looked at first (120, 121). That isn't said, and then neither is 13604.

A statement's own document is checked only when it runs: the server creates the procedure, and it fails there
(`A_statement_s_own_document_is_checked_when_it_runs_and_a_view_s_at_create`). So nothing is warned of, and the result is unknown as
before. `TYPE` is the exception: a statement's own `FOR XML` with it is checked at `CREATE`, in every mode
(`A_statement_s_own_document_is_checked_at_create_with_type`).

**What a `FOR XML` writes its document from.** Where the server checks a document at `CREATE`, it checks its columns too
(`DocumentRefusals`; observed: `RefusedXmlDocumentObservationTests`):

| Mode | Refused | Error |
|---|---|---|
| `RAW`, `AUTO` | a column without a name, but for an `xml` one | 6809 |
| the same | a name twice, compared exactly, but for `xml` columns | 6810 |
| `RAW`, `EXPLICIT` | a `binary`, `varbinary` or `image` column without `BINARY BASE64` | 6829 |
| `RAW('')` | any columns without `ELEMENTS`, since the rows have no element | 6864 |
| `EXPLICIT` | fewer than three columns | 6801 |
| `PATH` | an attribute after content of its element | 6852 |
| the same | an attribute twice in one element | 6810 |
| the same | an attribute of type `xml` | 6851 |
| `PATH('')` | an attribute of the row, which has no element | 6864 |

- `ELEMENTS` writes each column as an element, which may have any name or none, so 6809, 6810 and 6864 don't apply to `RAW` and `AUTO` with it.
- The errors come after the query's own and before its relation's columns. `RAW` checks each column's name and type in the columns' order, then the row's
  element, then the names for one given twice. `PATH` takes the columns one by one: an element stays open until a column of another one comes, and one opened again is a new one
  (`XmlPathElements`).
- In `AUTO` a second table's columns go to an element of their own, so a name given twice counts only over one table source or a set operation.
  Nothing is said there of a binary column, nor of a name after one, since what the server refuses depends on the table's key.
- Nothing is said where a column's name or type isn't known, as that of an `xml` method isn't here, or where a name isn't one haruspex can read. The names a document is written with, and what else `EXPLICIT` asks of its columns, are in
  [decision 0272](0272-a-document-s-names-are-read-as-sql-server-reads-them.md).

**A document where rows are taken.** `FOR XML` (6819) and `FOR JSON` (13602) on a cursor's query or a `SELECT INTO` are refused as the text is parsed, in the
text's order with what else is, so over a missing table too (`DocumentForRows`; `A_document_for_a_cursor_or_a_select_into_is_refused`). A `SELECT` that sets
variables is created with either, and every call of a procedure that has one fails, so the walk ends there. A scalar function with one is read as if the clause weren't
there: it gives that value where the server writes the function into the query that calls it, and fails where it doesn't
(`A_select_that_sets_a_variable_with_a_for_clause_fails_each_call_but_of_an_inlined_function`).

`JsonPathKeys` decides the keys for the object inference types and for the refusal, so the two can't differ. `ForQueries` decides
what is a table from the text alone. A rowset function the level lacks is a missing object, so nothing is said where the level lacks
it or isn't known; nor where a column's name isn't known, or is one a deployment changes.

**Conversions.** `ConversionChart` says which pairs the server converts by itself. It gives 257 for one it converts only with `CAST` or
`CONVERT`, and 206 for one it never converts; and 206 for a `max` value into `sql_variant`, which the chart, of types without lengths, can't
say. `RefusedConversionObservationTests` compares each pair of the built-in types, in each kind of place, with the server.
`ConversionRefusals` looks where the server converts without being asked:

| Place | What is converted |
|---|---|
| `SET`, `DECLARE`, a `SELECT` or `UPDATE` that sets a variable, `+=` and its like included | the value, to the variable's type |
| `INSERT`, `UPDATE`, `MERGE` and `OUTPUT INTO` | each value, to its column's type |
| A call of a scalar function, or a table function in a `FROM` | each argument, to its parameter's type |
| `RETURN` | the value, to the function's type, or a procedure's `int` |
| A parameter's default, and a column's `DEFAULT` | the default, to its type |
| `ISNULL` | the second argument, to the first's type |
| `CASE`, `COALESCE`, `IIF`, `CHOOSE`, a `VALUES` list, a set operation | each value, to the one of them that ranks highest |

A value of several rows or branches is one value: `CASE` finds one type first, and an `INSERT`'s rows are combined column by column before anything is
stored. A `NULL` literal, and `DEFAULT` in an `INSERT`, convert to any type. The queries of set operations are combined at once where they are of
one kind, whatever the parentheses, so `1 UNION ALL date UNION ALL datetime` is a `datetime` though its first two alone are refused; `EXCEPT` is
always combined two at a time (`QueryChain`).

`json`, `vector` and the CLR types have no published rank. Each is above every type that has one, and `json` above a `vector`, but a `vector` beside a string is
taken as the string. Every place in the table's last row agrees on that. Nothing is said where a `vector` stands beside a string or a value of no known type,
since how long the string is isn't modelled.

A write through a view, a synonym, an inline function, a CTE or a derived table stores its values in the table underneath, whose columns the server checks them against
(`WrittenColumns`; observed: `RefusedWriteObservationTests`). It does where every column the write names is a plain column of one table, whatever joins, `TOP` or
expressions of its own the source has. Nothing is said of any other write: where it names an expression's column, or goes through a `DISTINCT`, a `GROUP BY`, a table's
history or a view `WITH CHECK OPTION` that has a `TOP` or an `OFFSET` in or under it, the server creates one through a view, an inline function or a CTE, which fails when it runs (4406, 4403, 4427), and refuses one through a derived table for that (4421, 4418).
It refuses one that names columns of two tables too (4405, or 4420 through a derived table; observed: `What_can_not_be_written_through_fails_when_it_runs_and_through_a_derived_table_is_refused`). An `OUTPUT INTO` writes through
a synonym for a table alone (330). A synonym counts as an object that may not be there ([decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md)), so a write
through one is left unknown without a warning.

Through a view, an inline function or a CTE that can't take the write, the server doesn't read what an `UPDATE` sets, its variables' values and its subqueries included, or the `OUTPUT` of any write: a value it
would refuse there refuses nothing, and neither does a column named twice, a derived table, a `VALUES` list or a document it refuses anywhere else
([decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md)), or a column it can't find
([decision 0230](0230-a-column-sql-server-can-t-find-is-a-warning-where-it-reaches-no-output.md)). It still reads the rest of the statement, and all that a `MERGE`'s `UPDATE` sets
(observed at 100, 160 and 170: `What_an_update_sets_and_a_write_s_output_are_read_only_where_the_write_can_be_made_through_its_target`). So those two parts are checked only where the write surely can be made
(`WrittenColumns.Reads`). Where it names columns, that takes plain columns of one table. A `DELETE` takes a query of one table, whose expressions' columns are no obstacle. An `UPDATE` that sets
variables alone and a `MERGE` that only deletes take any query with a plain column in it, joined or not, whose first source in the `FROM` takes a write. The server goes by that one, as written and
whatever the join, and down through it: `SELECT k2.z FROM dbo.once AS o JOIN dbo.k2 AS k2 ON …` takes none where `dbo.once` has a `DISTINCT` (4403), and does with `dbo.k2` first. A `MERGE` that sets a column goes by the column. Nothing is said of the two parts otherwise, or through a derived table that can't take the
write, a table read `FOR SYSTEM_TIME` or a multi-statement function (270), which are refused for that.

So some refusals are missed. A `DELETE` through a table joined to a `VALUES` is read as one of one table, and counts here as one of a join. The server reads the two parts through a view that is a `UNION ALL` or partitioned and through one an `INSTEAD OF UPDATE` trigger makes writable
(`UnreadAssignmentObservationTests`), and HAR2109 and HAR2110 say nothing there.

A write to a temporary table that names one of its columns twice (264) is created, and each call that reaches it fails there, without reaching a `CATCH` of its own procedure. The call sends
the results before it and then the error; one that misses the write, in a branch or a loop not taken or after a `RETURN`, ends well with all its results
(`A_call_that_misses_a_write_naming_a_temporary_table_s_column_twice_ends_well_and_one_that_reaches_it_sends_what_came_before_it`). So the walk's path ends at the write: a procedure whose
every call reaches it has no result set listed, since none of its calls ends well, though they send some. Names count as one only where they are written alike, as the
collation that compares them is tempdb's.

Nothing is said where a type isn't known exactly (`OperandTypes`), so a value typed for the rest of the module may still be one the server
refuses. Nor is it where the server gives another error first, or none until the statement runs: an `INSERT` whose columns aren't all known (207) or aren't as
many as its values (120, 213), the columns from one that can't be written on (271, 272, 273, 1077, 8102), a call with too few or too many arguments (313,
8144), a recursive CTE's queries (240), an `EXEC`'s arguments, and a temporary table's columns.

**What a clause says as a whole.** Some clauses are refused for what they say, whatever the types in them are otherwise taken for (`ClauseRefusals`,
`GroupRefusals`, `CallRefusals` and `SortConstant`; observed at each level from 100 to 170: `RefusedClauseObservationTests`):

| Clause | Refused | Error |
|---|---|---|
| `TOP`, `FETCH`, `OFFSET` | any type but `tinyint`, `smallint`, `int` and `bigint`, the `NULL` literal too | 1060, 10743 for `OFFSET` |
| the same | a column of their own query, in a subquery of them too | 4115 |
| `ORDER BY` | a position the select list doesn't have; any other constant; a variable | 108, 408, 1008 |
| the `ORDER BY` of a window, of `WITHIN GROUP` and of `JSON_ARRAYAGG` | a whole number from 1; any other constant | 5308, 5309 |
| `GROUP BY` | an item without a column of its own query, but for one with a call that is refused for itself, `NEWSEQUENTIALID()` (302) or `UNISTR('a')` (9844); one with a subquery or an aggregate | 164, 144 |
| the select list, `HAVING` and `ORDER BY` of a grouped query | a column of that query that no item has, outside every aggregate, but for one that may be an item under its own name (decision 0269) | 8120, 8121, 8127 |
| `SELECT DISTINCT … ORDER BY` | a column or an expression that isn't selected, with the same exception. Where that isn't sure, or a column is sorted by twice (169), what the `DISTINCT` compares (421) is said with "unless it finds another error first" | 145 |
| the `ORDER BY` of a statement's own set operation | an expression | 104 |
| a set operation | queries of different numbers of columns | 205 |
| `SELECT … INTO` | a column without a name | 1038 |
| a table variable, or the table a function returns | a name twice, spaces at its end aside | 2705 |

- A `TOP` or an `OFFSET` is read outside its query. `TOP (g.a)` in a subquery is the outer query's `g.a` where there is one, though the subquery has a `g` of its own.
- A `TOP … PERCENT` is converted to a `float`, so it takes `'5'` and `2.5` and refuses a date (257).
- A `decimal` is refused by its type, but the server works a constant out first and takes one without a fraction: 5000000000, which is a `decimal` to it, `2.` and
  `CEILING(2.5)`. So a `decimal` that isn't a variable or a literal counts only where its scale isn't zero. In a subquery the server doesn't work it out, so `(SELECT 2.)` is refused.
- `ORDER BY 'a'` sorts by the column `a` where the select list has one. A string that may be a column's name says nothing, nor does one of spaces alone where a column has no name. An empty one is refused even there.
- A constant is a literal, signed or in parentheses, or `NULL`, or a whole number the server works out, such as `1 + 1` ([decision 0271](0271-a-sort-by-a-constant-the-server-works-out-refuses-its-module.md)). It works out others, such as `LEN('a')`, but not `UPPER('a')`.
- The columns of a table variable are read before anything the module names is looked for, so 2705 refuses it over a missing table too, but not over a missing type (2715).
- A query is grouped where it has a `GROUP BY`, a `HAVING` or an aggregate of its own. An aggregate is of the innermost query that has a column in it, so `(SELECT h.k + SUM(g.a) FROM h)` groups
  the query of `g`, and is created. What a correlated subquery reads counts, and a star in the select list does, but not under `EXISTS`.
- A column that is only `NULL` ([decision 0258](0258-a-column-that-is-only-null-is-the-null-literal-to-what-reads-it.md)) is refused beside a group where it stands alone in the select list or the `ORDER BY`. Inside most expressions the server takes
  it, as in `MAX(d.k) + d.n`, and in `HAVING d.n IS NULL`; it refuses `ISNULL(d.n, 1)` and a window sorted by it. Nothing is said of it inside any expression.
- The server works constants out before it looks at the groups, and never comes to a column that goes with them: `a` in `CASE WHEN 1 = 0 THEN a END`, `COALESCE(1, a)`,
  `CASE WHEN a = NULL THEN 1 END` and a correlated `WHERE t.v = a AND 1 = 0`. So a column inside a condition, a `CASE`, an `IIF`, a `COALESCE` or a `NULLIF` counts only where everything that decides
  whether it is reached reads a column, a variable or a subquery, and is compared with nothing that may be `NULL` already (`WorkedAway`). A `GROUPING` is worked out too where every grouping set has its column, and is taken so under a `ROLLUP` as well, where the server keeps it: a refusal missed there. It works `ISJSON(NULL, VALUE)` out as `NULL`. An `ISJSON` of any other text without a column is taken to be worked out as well, though the server keeps `ISJSON('{}', OBJECT)`: missed too. It keeps `a * 0`, `a + NULL` and `ISNULL(1, a)`, and
  every column but those: `What_the_server_works_away_is_not_said_to_be_read` has each beside its nearest.
- A column that an item has only inside an expression, `GROUP BY a + 1`, may be read as `a + 1` and not as `a`. Nothing is said of it.
- An expression a `DISTINCT` or a set operation is sorted by counts only where it surely stays one (`ComputedExpression`). The server takes `CASE WHEN 1 = 1 THEN id END` and
  `CASE id WHEN NULL THEN 1 ELSE id END` for the column `id`. Beside a selected expression, only a column that is neither selected nor inside one counts.
- A derived table's, a CTE's, a subquery's and a view's set operation may be sorted by an expression.
- With a `FOR` clause on the last query of an `INTERSECT`, a subquery counts the document as that query's one column, and a statement counts the query's own columns.
- An `INSERT`, `UPDATE`, `DELETE` or `MERGE` gives 207 for a column in its `TOP`, which isn't checked.

They come in the order the server binds a query: the `FROM`, the `WHERE`, the `GROUP BY`, the `HAVING`, the select list, the `ORDER BY`, and then `TOP` or
`FETCH`, `OFFSET`, `DISTINCT` and `INTO`. Within a clause each is found after its item's own expression, in the text's order, and before what the item's type is compared as (305). Some come elsewhere:

- Without a `GROUP BY` or a `HAVING`, the server finds a column outside every aggregate only at the first aggregate, `SUM(x)` in `SELECT a, SUM(x)`, once that one is found to be refused or not.
  So `a + MAX(a) + ABS(@d)` is refused for `a` before the type of `@d`, and `MAX(a) + a + ABS(@d)` after it.
- In a query already known to be grouped, a column that a subquery reads is found at the end of its own item in the innermost query with it, in the order that query is bound: one join's condition, the
  whole `WHERE` or `HAVING`, one entry of the select list or the `ORDER BY`. In `CONCAT((SELECT a), ABS(@d))` it comes before the type of `@d`, and so it does in `(SELECT ABS(@d) FROM u WHERE u.id = a)`.
- An error that goes unsaid keeps its place too: a window function in a `WHERE` or a `HAVING` (4108, 8121), an aggregate in a `WHERE` or a join (147), and one over the columns of two queries (8124).
  So does a column that the server would work away in a grouped query, where it stands before the first aggregate of one without a `GROUP BY`.
- So do a column that two sources have (209), a column of a source that isn't there, or isn't joined yet (4104), and a subquery of several columns where one value is wanted (116; observed:
  `UnsaidErrorOrderObservationTests`). Each is found where it stands, so what comes before it is still said without a doubt. In `t JOIN u ON v.id = 1 JOIN v ON …` the first `ON` is refused, since `v` isn't
  joined until after it. A subquery has its own errors before 116. What isn't read as a column has none: the kind `ISJSON` tests for, or a column that a `SET` writes.
  A table, a table type and a table declared in a body are refused for their computed columns before their defaults and checks.
- A rowset function that the level lacks (208), in the window of a view's or an inline function's query, is refused where it stands in that window, and before what the function is given.
- Two are hedged without need. Where a subquery in a window holds a refusal and a doubt, which of its clauses comes first isn't worked out. A name that both tables of a `MERGE` have is taken for one of two
  sources (209) in a condition of `WHEN NOT MATCHED`, though only one table is read there.
- What a `SELECT` sets its variables to is converted after the columns before the first aggregate are looked at, so a conversion beside one is hedged.
- An aggregate with a subquery or another aggregate in it (130) is refused where the subquery starts or the inner aggregate ends. That error goes unsaid, and what follows it is said as "unless it finds another error first".
- A column in a window's `PARTITION BY` or `ORDER BY` is found before the function's arguments are looked at, and one in those arguments before their types are.

A set operation's widths come after both of its queries and before the types of its columns. What comes first
among those is in [decision 0288](0288-a-set-operation-is-refused-by-the-type-each-column-takes.md).

**A subquery in a `PRINT` or an `OUTPUT`** is refused as the text is parsed (1046, 10705), whatever is in it and over a missing table too, so it comes before everything found as the module is bound. Among what is
found as the text is parsed, it stands where the subquery starts (`MisplacedSubquery`).

**What a call is written with.** These are refused for how they are written, after what is inside them:

| Call | Refused | Error |
|---|---|---|
| `COALESCE`; `CASE` and `IIF`; `NULLIF` | nothing but `NULL` literals to give; the same; a `NULL` literal first | 4127, 8133, 4151 |
| `NTILE` | any type but a whole number's, or a number below 1; a column of its own query | 4116, 4195 |
| `STRING_AGG`'s separator | a type that isn't a string's; a variable of a `max` type; a column, or anything worked out from one or from a variable | 8116, 8734, 8733 |
| `LEFT`, `RIGHT`, `SUBSTRING` | a length that is a negative whole number, but of a `max` value, over which the module is created and fails at a row that isn't NULL | 536 |
| `JSON_VALUE`, `JSON_QUERY` | a literal whose first character, JSON's white space aside, is neither `{` nor `[`, or that has none | 13609 |

`COALESCE(NULL, CAST(NULL AS int))` and `COALESCE(NULL, (SELECT NULL))` are created, and so are `ISNULL`, `CHOOSE` and `CONCAT` of `NULL`s alone. `LEFT(n, -1.5)`, `LEFT(n, -@v)` and `SUBSTRING(n, -1, 1)` are created too.

The server runs `JSON_VALUE` and `JSON_QUERY` when it creates the module where both the text and the path are literals, and reads as far as the path needs: `JSON_VALUE('{"a":1', '$.a')` is created. Only a space, a tab and a line break may come before the
brace. A byte order mark, a no-break space, a form feed and a zero-width space are refused. `JSON_MODIFY`, `ISJSON` and `OPENJSON` of the same text are created, and so is every one with a path in a variable or a column.
Most other constants that fail are created too, and fail when the module runs: `CAST('a' AS int)`, `ABS('a')`, `CAST('' AS uniqueidentifier)` and `LOG('')`. A literal with a SQLCMD variable in it isn't the text a deployment sends, so nothing is said of it. Nor of one
without `N` that starts outside ASCII: it is changed to the database's code page first, where an em space is a space.

**A rowset function's arguments** are refused as the source is bound, before the rest of the query (`RowsetRefusals`; observed: `RefusedRowsetObservationTests`):

| Function | Refused | Error |
|---|---|---|
| `STRING_SPLIT` | a first or second argument that isn't a `char`, `varchar`, `nchar` or `nvarchar`; an ordinal flag of any type but `int` and `bit` | 8116 |
| the same | a flag that is a constant other than 0, 1 or `NULL`; one that isn't a constant | 4199, 8748 |
| `GENERATE_SERIES` | a type that isn't a whole number's, `decimal` or `numeric`; one other than the arguments' before it | 8116, 5373 |
| the same | a step of 0 where the start and the stop are constants too | 4199 |
| `OPENJSON` | an `xml` or a `sql_variant`, and a path of `json`; an `image` or a `rowversion` | 257, 206 |
| `REGEXP_MATCHES`, `REGEXP_SPLIT_TO_TABLE` | what isn't one of the four strings; a pattern or flags of a `max` type; flags of `nchar` or `nvarchar` | 8116 |

- The first argument the server refuses is named, after anything refused inside an argument. Nothing is said past one whose type isn't known.
- A literal's type counts: `NULLIF(300, 1)` is a `smallint` and 5000000000 a `numeric`, so neither is a flag. A `NULL` without a type is taken anywhere.
- A step of 0 is found only among constants. `GENERATE_SERIES(@a, 5, 0)` is created, and fails when it runs. So is one that starts at a written `NULL`, though not one that starts at `CAST(NULL AS int)`.
- Below the level that has the function, or where the project has a function of its name, nothing is said: the server looks for an object, and not at the arguments.
- Left out are a flag or an end that the server works out and haruspex doesn't, such as `ABS(2)`, a step of 0 with a fraction, `0.0`, a `decimal` beside a `numeric`, which are two types (5373), and two `decimal`s that no `decimal` of 38 digits holds (8116). Any other two `decimal`s are one type.
- A call that may be refused so and goes unsaid still has its place in the order. So has one whose argument's type isn't known. An error the server would come to after it isn't surely the first, and is said as "error 206, unless it finds another error first" (`PlacedRefusal.Unsaid`, `ModuleRefusal.AfterAnother`; observed:
  `A_fault_after_a_call_that_goes_unsaid_is_named_unless_another_comes_first`). One before it stays plain. The server gives the error of a call with a wrong number of arguments (313, 8144)
  before any other of the module, so beside one every error is said so, and beside a call in a project with a function of its name, or where no level is declared, whose place isn't known. A view's or inline function's own columns (4506) come after its whole query. The place of a `CAST` to a refused type (243) isn't told, so it is
  said so wherever there is such a call.
  In a window, a subquery's clauses aren't checked in the order they are written, so an error there is said so too where the subquery holds such a call, or an error of its own beside another.
- A call is refused over a table that isn't there, where the table comes after it. Nothing is said over a missing name.

**The order of conversions.** One is found where its expression ends, among decision 0233's operators, but for what a write stores:

- an `INSERT` stores after its source and `TOP`, and before its `OUTPUT`, in the order of its column list; `OUTPUT INTO` stores last;
- an `UPDATE` stores once every `SET` clause is bound, clause by clause, and finds a column set twice (264) at the clause that sets it again;
- a `MERGE` stores after every operator in it and before its `OUTPUT`, its variables too, with 264 before all of it, an `INSERT`'s before an `UPDATE`'s, whichever is written first;
- a column that an `INSERT`'s or `OUTPUT INTO`'s list names twice (264) is found at its second mention, after the values of the columns before it are
  stored: `INSERT INTO @t (i, j, i) VALUES (1, GETDATE(), 2)` is refused for `j`;
- a parameter's default comes before the body, and a table's `DEFAULT`s after its computed columns.

**A column named twice in a list.** Only a `SET` was checked for 264 before. So are the column lists of an `INSERT`, a `MERGE`'s `INSERT` and an `OUTPUT INTO` now,
since each can store a refused value too, and the server may give 264 first. Nothing is said where the server takes such a list or gives
another error first (observed at 100, 160 and 170):

- `DEFAULT VALUES`: an `INSERT`'s it takes; a `MERGE`'s it refuses with 264, and that is warned of;
- more or fewer columns than there are values (109, 110, 120, 121), and a star, whose width isn't followed here;
- a column that isn't there (207);
- a computed column or rowversion named before the second mention in an `INSERT` or `OUTPUT INTO` (271, 273); named after it, 264 comes first;
- a table variable's identity column anywhere in the list (1077);
- what wasn't observed: an identity column in an `OUTPUT INTO`;
- a table that isn't the project's or a table variable: a temporary table, whose names are read when the statement runs, or a synonym, whose module is unknown without a warning, but typed for an `INSERT` into a
  graph table and an `OUTPUT INTO`.

A `MERGE` is refused for it before a computed column, a rowversion or an identity column of its list.

**One column by two names.** A view, an inline function, a CTE or a derived table may give a column of its table two names, `SELECT v, v AS v2`. A write that stores a value in both is refused as one that names it twice
is (264; observed: `A_column_stored_twice_through_another_source_is_refused_unless_a_trigger_runs_instead`):

- so is an `INSERT` that lists no columns, through a source that has the column twice;
- two actions of a `MERGE` may store the column by one name, and not one by each;
- it is taken where an `INSTEAD OF` trigger for that write runs on the view, or on one it reads, and the two are different columns of that view. With more than one such view, the first on the way decides. So a view that names a
  column twice, over one with a trigger that has it once, is refused, and so is one name written twice, whatever the trigger. A trigger of the table changes nothing;
- it is found where a name written twice is, but in a `MERGE`: there it comes after every value is bound, and a value of the wrong type for the column may be found before it or after. No rule was found for
  which, so the warning says that there may be another error first (observed: `Another_error_may_come_before_a_merge_s_two_names_of_one_column`).

It is said only where every column stored is a plain column of one table. Through a `DISTINCT` or a `GROUP BY` the server creates the module, but for a `MERGE` whose `INSERT` names a column twice, which is warned of
([decision 0292](0292-a-write-through-another-source-is-refused-as-one-of-its-table.md)). Through a
`UNION ALL` it may refuse any other write that names one twice (264), and those are typed. So is
an `INSERT` through a view from a query with a star, an `UPDATE` that changes one of the two with `.WRITE`, and what is refused for something else: too few or too many values (109, 110, 213), a column that is computed (271) or isn't there
(207), two tables (4405) and a trigger for one action of a `MERGE` and not another (5316).

**A graph table's pseudo column.** A write that sets or lists one, `$from_id` say, through a view, a CTE or a derived table of plain columns alone is refused (207), as is one through a synonym by the rule of the table. The module is
unknown, without a warning. One that has an expression or a pseudo column among its columns may have it, so the module is typed.

Where the collation may or may not take two names for one, the module is unknown without a warning.

**At which levels.** All hold at every level from 100 to 170 (observed: `A_document_is_refused_alike_at_every_level`,
`What_the_server_refuses_as_it_parses_is_refused_alike_at_every_level`,
`A_module_with_a_refused_conversion_is_warned_of_with_the_server_s_first_error`), so an unknown level changes nothing but for a
rowset function's. At a level outside those, nothing is said.

**A gap in what a failing call lists.** SQL Server fails every call of a procedure that makes a temporary table with two columns of one name (2705), by `CREATE TABLE` or `SELECT … INTO`, before the call sends
anything, even where the statement is never reached (observed at levels 100, 160 and 170: `A_temporary_table_made_with_a_column_twice_fails_every_call_before_it_sends_anything_reached_or_not`).
The walk ends only the path that reaches the statement, so results may be listed for a procedure none of whose calls ends well. The same holds of a `SELECT` that sets variables and ends in
`FOR XML` or `FOR JSON` (6819), above. By `SELECT … INTO`, and for 6819, only a call that reaches the statement fails where the statement names something that may not be there, such as a temporary table.

Only the procedure that makes the table sends nothing. One that calls it without a `TRY` sends what comes before the call, the error, and then what comes after it; no result of the caller is listed, as for any call
that ends in an error. A caller's `CATCH` runs, and its results are listed.

A warning says so, and which calls fail, there and where a write names a temporary table's column twice (264)
([decision 0263](0263-a-statement-that-always-fails-is-warned-of.md)).

**A call of an `xml` value's method** is refused for how it is written (`XmlMethodRefusals`; observed: `RefusedXmlMethodObservationTests`). The server looks at what the instance and the
arguments hold, then in this order at:

| What | Refused | Error |
| --- | --- | --- |
| the instance | a type without methods; for `nodes()` in a `FROM` | 258; 9506 |
| the name | none of the methods, in lower case, or `nodes()` in an expression; `modify()` in an expression | 227; 8137 |
| the number of arguments | any but two for `value()` and one for the rest | 174 |
| each argument | one that isn't a string literal | 8172 |
| the type `value()` names | `xml`, `text`, `ntext`, `image`, `sql_variant`, a CLR type, or a length or precision out of range | 9500 |
| the place | a `GROUP BY`, however deep | 4148 |
| the path | one that may find several nodes, for `value()`; one that ends in an attribute, for `query()` | 2389; 2396 |
| a `nodes()`'s column list | more than one name | 8159 |

- A `nodes()` in a `FROM` is looked at for its number of arguments (174) and then its instance (9506) before what its argument holds.
- Where the call reads a column that its query, already known to be grouped, has in no group, the server refuses the column (8120, 8121, 8127) and doesn't come to the path.
  Where it works that column away, as in `CASE WHEN 1 = 0 THEN g.x.value('/a', 'int') END`, or the column is only `NULL`, it doesn't come to the path either, and creates the module. So since 1 Jan 2027 nothing is
  said of the path there; before that, haruspex said 2389 or 2396, which was untrue
  (`A_path_is_taken_where_the_column_its_method_reads_is_in_no_group_and_worked_away`).
- After an argument with a function over a window, a function's call or a subquery of anything but one column, which may have an error of its own (4108, 174, 116), a call's error is said as "unless it finds another error first".
- Each takes its place in the text among the other errors, as an operator's does. A `PRINT` takes no method either (2722), and says so after whatever its expression is refused for.
- A call written `g.x.value(…)` may be a function's in a database `g` ([decision 0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md)). Over an `xml` column
  `value`, `exist` and `query` are refused there too, whatever their arguments (327), so their errors are said and hedged. `modify`, any other name and a column of another type reach the function, so
  258, 227 and 8137 are said only of a variable, an expression or a column in brackets.
- The server takes `CASE WHEN 1 = 1 THEN '/a' END` for a literal, so 8172 is said only of a variable, a column, a number, a binary, `NULL`, a subquery, a `+` and a literal with a `COLLATE`.
- Left out are `xml` with a schema collection, whose paths are read by its types; a path of a form haruspex doesn't read, which may have a syntax error of its own (2209); a method of a CLR type (6506);
  a type `value()` names that no built-in type has; and `modify()` in a `SET`.

**Left out.** An `XMLSCHEMA` that has no place or no type for a column (6847, 6855, 6863), a binary column in `FOR XML AUTO` (6830, 6831), a name
twice in `AUTO` over two tables whose columns stand in one element (6810), and `FOR XML AUTO` for a set operation over no table (6800) are refused too, and aren't
checked: a value or a view's own query with one is typed.

So are these, whose module is typed: in a table variable, a table type or the table a function returns, a `DEFAULT`, whatever it is, on a `geography`, `geometry` or `hierarchyid` column, and any expression with such a value in it
(1750, 2785), after which another refusal is said with "unless it finds another error first"; a constant the server works out that isn't on decision 0271's list, such as `LEN('a')` (408, 5308, 5309); a constant it works out as `NULL`, `TOP (2 + NULL)` (1060); a number of rows that is negative or too large (127, 1031, 10742,
10744); an aggregate or a window function in a `TOP` (162, 4108); a column twice in an `ORDER BY` (169); a separator worked out from literals alone, or by a call that isn't typed, such as `UPPER(',')` and
  `REPLACE(@s, 'a', 'b')` (8733); a percentile below level 110 (10762), which comes before a column beside its group;
  JSON worked out from literals, such as `'a' + 'b'` (13609), a path that isn't one (13607) and a `strict` path that finds nothing (13608), beside JSON in a literal; an aggregate over the columns of two queries (8124); a `GROUPING` of a column that isn't grouped by (8161); a number with a `COLLATE` in a `GROUP BY` (447); and a temporary table made in a
function (2772).

Where one of these stands beside a refusal that is checked, the warning names the one it checks, and the server may name another:

- 121 for an `INSERT` of more columns than it lists, 194 or 199 for a `SELECT` that assigns to a variable beside an `INTO` or an `INSERT`, and 8161 for a `GROUPING` of a column that isn't grouped by, before what an `ORDER BY` or a column without a name is
  refused for;
- 4108 for a window function in a `WHERE` or a `HAVING`, before what is in that function, but after a column beside its group in the same clause (8121);
- 4108 for a window function, and 147 for an aggregate, in the `WHERE` of a subquery, before a column that the subquery reads outside the groups of the query around it;
- 140 for an `UPDATE()` outside a trigger, and 4109 for a window function inside a window, before a column beside its group;
- 4195 before what an `NTILE`'s subquery reads outside its groups;
- 13636 for a `NULLIF` of two values of the type `json`, before a column beside its group;
- 414 for an `UPDATE` with a join in its `FROM`, of a view with an `INSTEAD OF` trigger, before a value it can't store;
- 415 for a `DELETE` with a join in its `FROM`, through such a view, before what is refused in the rest of it;
- 271 for a computed column written through another source, before what is refused in the `OUTPUT` or for a column named twice;
- 345 for an `OUTPUT` that calls a scalar function of the project, before what is refused in that function's arguments;
- 8102 for an `UPDATE` that sets an identity column, before what is refused in its `OUTPUT`;
- 10753 for a `PERCENTILE_CONT` or a `PERCENTILE_DISC` without an `OVER`, before a column beside its group;
- 130 for an `APPROX_PERCENTILE_CONT` or an `APPROX_PERCENTILE_DISC` whose percentile is an aggregate or a subquery, before that percentile's type or a constant it sorts by;
- 243 or 8117 for a `PERCENTILE_DISC` whose percentile is of a type the server doesn't know or of a CLR type, before the `xml` it sorts by (305).

**Conversions left out:**

- *Which of several values a `MERGE` stores is refused first.* No order was found. For some values it is the last in the text, and for some the same
  one whichever is written first; and renaming a variable can change it (observed: `Which_of_two_values_a_merge_can_t_store_comes_first_follows_no_order_found`).
  The warning names the first in the text, and the server may name another; the module is refused either way.
- *The arguments of built-in functions other than those above* (8116, 257), `CHOOSE`'s index among them:
  [decision 0235](0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md) adds them.
- *A column of nothing but `NULL`*, whose type haruspex doesn't know. The server takes it as it takes `NULL`, so nothing it refuses is missed where it is stored.
- *An `INTERSECT` after another set operation without parentheses.* The server takes it first and the parser haruspex reads with doesn't, so the queries it groups aren't
  the server's (`QueryChain.Regrouped`).

A view or function refused for an error haruspex doesn't check, these among them, counts as created. The server then creates a
procedure over it, deferring the statement, whatever else that statement has wrong. So for a refusal found as the module is bound, such as
6800 or 13601, the warning that the procedure can't be created is untrue: it's created, and fails when it runs (208). This was so
before for a derived table's columns (8155). 422 and `FOR BROWSE` are found as the text is parsed, so theirs stay true. Each refusal
checked narrows it, and it stays for any that isn't.

**Alternatives.**

- *Warn of any CTE a statement doesn't read.* Most of those are created, so it would be untrue.
- *List what saves the `SELECT`, and refuse the rest.* Shorter, but a kind of expression not observed would be said to be refused.
