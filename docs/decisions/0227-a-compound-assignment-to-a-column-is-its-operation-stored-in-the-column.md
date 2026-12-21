# A compound assignment to a column is its operation, stored in the column

**Date:** 18 Dec 2026

**Decision.** A compound assignment to a column, an UPDATE's or a MERGE's `SET c op= e` for the nine operators of [decision
0224](0224-a-compound-assignment-is-its-operation-converted-to-the-variable-s-type.md), is typed as `c = c op (e)` on the target's
own column, stored in the column's type as any value an UPDATE writes is. A variable set beside a column, `SET @v = c op= e` or
`SET @v = c = e`, takes the value the column stores. Where the server refuses that pair, haruspex says so: a procedure that sets a
variable beside a column of a permanent table or a table variable that the variable can't hold is not created, and its results are
unknown; a call that reaches such an assignment to a temporary table fails there; and a MERGE refuses both forms. A SET list that
sets one column twice, in either form, is refused the same way (264). Where whether the server accepts the pair depends on what
the project doesn't give (a temporary table's string column has tempdb's collation), the variable is unknown.

**Context.** Observed on SQL Server 2025 RTM-CU10, the same at compatibility levels 160 and 170
(`ColumnCompoundAssignmentObservationTests`):

- the column's operation is the variable's, then stored: `int` 1 `+= 1.5` stores 2, `tinyint` 250 `+= 10` fails with 220 (value
  260), and with ANSI_WARNINGS and ARITHABORT off stores NULL; a string too long for the column is error 2628, where a variable is
  cut without one; the collation is the column's;
- the column read is the target's: with `#t` and `#u` both having `n`, `UPDATE #t SET n += 1 FROM #t JOIN #u …` reads `#t.n`,
  where `SET n = n + 1` is refused as ambiguous (209); every clause reads the row before the update;
- `SET @v = c op= e` and `SET @v = c = e` give `@v` the stored value: a `varchar(3)` column `+= 'cake'` under ANSI_WARNINGS off
  stores `'abc'`, and a `varchar(10)` variable gets `'abc'`; a `decimal(6,3)` variable set with a `decimal(5,2)` column `= 1.2345`
  gets 1.230, not 1.235; 200 stored in a `decimal(2,0)` column under ANSI_WARNINGS and ARITHABORT off is NULL, in a `decimal(3,0)`
  variable too;
- the server accepts that only where the variable's type holds every value of the column's: another base type is 425 (`numeric`
  for `decimal`, `float` for `real`, `varchar` for `char`), a shorter string or binary type 426, fewer integer digits, places or
  fractional seconds 4187, a string column of another collation than the database's, the variable's, 549. An alias type is its
  base type. A permanent table's or a table variable's name is resolved when the body is compiled, so a procedure doing it is not
  created even where it is never reached; a temporary table's when the statement runs, so the procedure is created and a call that
  reaches the statement gets the results before it, then the error, without reaching CATCH;
- a MERGE refuses both forms when it is compiled (10723);
- a SET list that sets one column twice is refused (264), in the plain form, the compound form and `SET @v = i += 1, i += 2`,
  qualified or not, in an UPDATE or a MERGE, at CREATE for a permanent table or a table variable and when the statement runs for
  a temporary table (`A_procedure_setting_a_column_twice_is_not_created`). Before this decision, `SET @v = i += 1, i += 2` was
  unknown only because the compound form was, and `SET i = 1, i = 2` was typed.

Before this decision, haruspex made a wrong claim here. A probe found `UPDATE #t SET @v = d = x`, with `d decimal(2,0)` and a
`decimal(3,0)` variable, typed not null under the default sessions, where the server returns NULL with ANSI_WARNINGS and ARITHABORT
off. It also typed a procedure the server refuses to create (425).

**Alternatives.**

- *The variable given the right side converted to its own type*, as before. That is not what the server gives it, and misses the
  NULL the column's conversion makes.
- *The column read by its name in the statement's scope*, as the written-out form reads it. Where another source has a column of
  that name, that is ambiguous, so the compound form would be unknown where the server runs it.
- *A refusal as one unknown variable.* The server refuses the whole procedure at CREATE, as it does a repeated CTE name, so its
  results are unknown with the same words, "the procedure cannot be created".

**Reason.** The server runs the written-out form on the target's column and hands the variable the stored value, so typing them
so claims exactly what holds, through rules already observed for each operator and each conversion.

**What it costs.**

- A call that reaches a refused assignment to a temporary table inside TRY fails without reaching CATCH, but the walk ends the
  path there as it ends one at THROW, which CATCH does catch. So it lists CATCH's result sets as possible too: an extra path,
  which claims nothing false, only less than holds.
- Some forms the server refuses at CREATE are still typed, as they were before: an operation the server refuses in the plain
  form, after a RETURN, or in a MERGE (402, 206, 260, 8117). No call of a module that isn't created succeeds, so those claims are
  vacuous, not false; a warning at such a module would say so.
- Only procedures and query files were checked at first. [Decision
  0232](0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md) checks every module that can hold such a
  write, a multi-statement or scalar function and a trigger too, and warns of each where the refusal is sure (HAR2109).

**In the code:** `Typer.AssignedValue` in `Haruspex.SqlServer.Inference`, which builds the operation on the target's column;
`Walker.Set` and `Walker.Received`, which store it and give the variable the stored value; `ReceivingVariable`, which decides
whether the server accepts the pair; `Walker.NotCreated`, which finds a refusal that `ProcedureCalls.NotCreated` applies with a
repeated CTE name, and `Walker.FailsWhenRun`, which ends the path at one when it runs. Tested by `CompoundAssignmentTests` and
`UnknownCountTests`.
