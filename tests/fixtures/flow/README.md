# Fixture: flow

An invented sales, staff and parts schema for statement flow: procedures built from several statements
through temporary tables, table variables, control flow and CTEs. No part of it comes from a real system.

| Procedure | Covers |
|---|---|
| `flow.region_report` | the staged report: `DROP TABLE IF EXISTS`, `SELECT … INTO #t` from a left join, `DELETE` in a branch, `UPDATE … FROM` joining a written value into a column, and `FOR JSON PATH` over the temporary table. The check on `amount` survives the table |
| `flow.region_sales` | accumulation in a table variable inside `WHILE`; the result is the table variable's declaration |
| `flow.sales_by_mode` | a guard that `THROW`s; two branches returning different rows at one position (a union); a `RETURN` that leaves both results out (`not-run`) |
| `flow.part_list` | `CREATE TABLE #t` with a check, `INSERT … SELECT`, `ALTER TABLE … ADD`, `UPDATE … FROM`, and `TRY … CATCH` that rethrows |
| `flow.part_counts` | `CREATE TABLE #t WITH (DISTRIBUTION = ROUND_ROBIN) AS SELECT` from a left join: the query's columns, as `SELECT … INTO` makes them, nullable on the optional side, with the checks on `unit` and `quantity` |
| `flow.org_chart` | an employee hierarchy by a recursive CTE; `lead` is never null in the anchor and null only through the recursive member |
| `flow.staff_moves` | a `SELECT … INTO` column from a variable (never null here, nullable to SQL Server) made nullable by an `UPDATE` on one path only, read after the paths join |
| `flow.chain_up` | a `WHILE` loop that inserts into a temporary table, writing nulls into a column that started never null |
| `flow.notes_or_names` | two branches returning JSON objects of different keys, one left out when null: the Zod union keeps each object's keys whichever branch produced it |
| `flow.caught_report` | `TRY … CATCH` whose `CATCH` returns a result after an error at any of three points: unions at each position, and later results that may not run |
| `flow.bill_of_materials` | a bill of materials by a recursive CTE with a column list, read by a second CTE; the quantity's check carried through both |
| `flow.sale_card` | guards: a `THROW` when the parameter is NULL, and `@@ROWCOUNT = 0` straight after a `SELECT` that may assign nothing, which proves every variable it assigns; a `COUNT_BIG` assigned from an aggregate without `GROUP BY`, even over no rows |
| `flow.sale_receipt` | an existence guard read with `UPDLOCK, HOLDLOCK` in a transaction the procedure began at `READ COMMITTED`: the reads before its `COMMIT` find the sale, and one after it may not (`read-twice` at the guard) |
| `flow.sale_line` | a key added by `ALTER TABLE … ADD PRIMARY KEY` to a table `SELECT … INTO` made: a `FOR JSON … WITHOUT_ARRAY_WRAPPER` subquery and a query that fix it read at most one row |
| `flow.region_card` | a table variable keyed by its declaration, left joined to a temporary table keyed by its `CREATE TABLE`: at most one row |
| `flow.sale_digest` | a `GOTO` that skips a result on one path, so the results after it move up (`not-run`); `SET ROWCOUNT 1`, which leaves a query of many rows at most one; `WAITFOR DELAY` and `SET LANGUAGE`, which change no type |
| `flow.sale_trail` | statements that assign a variable they read: `SELECT @before = @note, @note = s.note`, where each row reads the row before, and `UPDATE #t SET carried = @carried, @carried = …`, whose column reads the variable after the same row's assignment; both read to a fixed point |
| `flow.sale_totals` | compound arithmetic: `SELECT @total += …, @sales += 1` over the sales, a `tinyint` count kept a `tinyint`; `UPDATE #t SET @running += amount`; `/=` rounded to the declared scale, `*=` by a decimal cut to an int, `+=` a parameter that may be NULL, and a `datetime` `+=` days |
| `flow.sale_letters` | compound strings: `+=` cut to a `varchar(12)`, notes joined over rows (NULL when one is), notes and region codes (by `\|\|=`) joined from a value NULL for some calls, which stays NULL, a `char(5)` whose pad leaves no room, and `nvarchar` text added to a `varchar` |
| `flow.region_flags` | compound bitwise operators: `\|=` flags on a `tinyint`, `\|=` an int into a `bit`, `^=` toggling a `bigint`, and `&=` a parameter that may be NULL |
| `flow.sale_adjustments` | compound assignments to columns of a temporary table, read through `OUTPUT` and after: `+=` a parameter that may be NULL and `*=` a decimal, each stored in the column's `decimal(9,2)`; `SET @last = touched += 1`, which gives the variable the value the `tinyint` column stores; `\|\|=` on a `varchar`; and `\|=` through a `MERGE`'s `UPDATE` |
