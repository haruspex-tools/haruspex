# A compound assignment is its operation, converted to the variable's type

**Date:** 17 Dec 2026

**Decision.** A compound assignment to a variable, `@v op= e` for `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=` and `||=`, is typed
as its written-out form `@v = @v op (e)`: the operation as that operator types it, with `e` as one operand, then converted to the
variable's declared type as `SET` converts a value. Each rule the operator follows holds unchanged, under the same assumptions
about the callers' sessions (ANSI_WARNINGS, ARITHABORT, NUMERIC_ROUNDABORT, CONCAT_NULL_YIELDS_NULL): a pair the server refuses, or
one not modelled, is unknown; the value may be null when an operand or the value before may be; an overflow or a division by zero
in the operation or in the conversion is NULL only where those options allow. A compound assignment to a column (`UPDATE #t SET
n += 1`, and `SET @v = n += 1`, where the operator is the column's) is not modelled, and stays unknown.

**Context.** Observed on SQL Server 2025 RTM-CU10 (CompoundAssignmentObservationTests):

- the right side is one operand: `SET @i -= 1 - 1` leaves 10 at 10;
- the operation comes first and the conversion after: an `int` 1 `+= 1.5` is 2 (numeric 2.5, truncated); a `tinyint` 250 `+= 10`
  fails with error 220, value 260, so the operation was int and only the conversion failed; a `decimal(5,2)` `*= 1.333` rounds to
  two places;
- a NULL operand, or a NULL variable, gives NULL, but a string `+=` under CONCAT_NULL_YIELDS_NULL off keeps the other string, as
  `+` does, and `||=` is NULL under either setting, as `||` is;
- a string is cut to the declared length, without an error, and keeps the variable's collation, not the operand's;
- the bitwise operators accept and refuse (402) the pairs `&`, `|` and `^` accept and refuse;
- over rows, `SELECT @v += x FROM t` and `UPDATE t SET @v += x` apply it to each row, in no order the server promises, and over
  no rows the value before stays (decision 0219's fixed point reads it so);
- `SET @v = n += 1` gives `@v` the column's new value, not `@v + 1`.

**Alternatives.**

- *A rule of its own for each operator.* Each would repeat what the binary operators already do, and could drift from it.
- *Typing a column's compound assignment too.* A column set by one is joined into what the column holds, which for a column a
  temporary table declares is its stored facts and its JSON, each read differently. It is left for a slice of its own. ScriptDom
  gives `SET @v = n += 1` as one clause with both a variable and a column, so the guard is needed to keep that variable unknown
  rather than typed as `@v += 1`.

**Reason.** The server runs the written-out form, so typing it as that form claims exactly what holds, with nothing new to
observe or keep in step.

**In the code:** `Typer.AssignedValue` and `Typer.Compound` in `Haruspex.SqlServer.Inference`, which build the operation and type
it, and `Walker.Assign`, which converts it. Tested by `CompoundAssignmentTests` and `UnknownCountTests`.
