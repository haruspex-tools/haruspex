# The null rule `arithmetic-overflow`

A null rule, `IrNullRule.ArithmeticOverflow` in the IR's model. A value may be null, or a result missing, because arithmetic that overflows or divides by zero may be made null by the engine or the caller's session (in SQL Server, a session with `ANSI_WARNINGS` and `ARITHABORT` off).

## What it means

It is arithmetic, a `SUM`, `AVG` or `PRODUCT`, a numeric function (`ROUND`, `ABS`, `POWER`, `EXP`, …) or a conversion that can overflow its type or divide by zero: an error by default, but NULL when the caller's session has `ANSI_WARNINGS` and `ARITHABORT` off, which a procedure cannot prevent. `COALESCE` or `ISNULL` with a value never null removes it.

The counters of a server's life (in SQL Server, `@@CONNECTIONS`, `@@CPU_BUSY`, `@@IDLE`, `@@IO_BUSY`, `@@PACK_RECEIVED`, `@@PACK_SENT`,
`@@PACKET_ERRORS`, `@@TOTAL_ERRORS`, `@@TOTAL_READ` and `@@TOTAL_WRITE`) have it for another reason: none was seen to be NULL. Each is an
`int` that counts from the server's start, and what one gives once it passes the largest `int` was not observed. Microsoft's reference
says that two of them overflow with a warning, and the server gives NULL for other arithmetic that does, so their detail says what wasn't
observed rather than when there is a NULL.

The rule names why, not which engine: in SQL Server the caller's session makes the value NULL, and a front end for an engine whose own rule gives NULL here would give the same rule.

## What to do

To change it, declare the callers' `ANSI_WARNINGS` or `ARITHABORT` on in the config file's `"session"`, or wrap it in `COALESCE` or `ISNULL`.
A counter of the server's has the reason whatever the options, so only the second changes it.

## What it rests on

Observed against SQL Server in `An_overflow_is_an_error_by_default_and_null_under_the_callers_ansi_warnings_and_arithabort_off` (`ExpressionObservationTests`). That the counters had a value is in
`The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed` (`FunctionObservationTests`).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
