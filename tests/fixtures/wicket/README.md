# Fixture: wicket

An invented ticket gate, for what a NULL argument does to a call: one procedure for each test that refuses a NULL, so that its
parameter is required, and one for each that looks like a guard but lets the NULL through
([decision 0158](../../../docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md)). Each form is observed in
`StatementFlowObservationTests.Refusals.cs`. No part of it comes from a real system.

| Procedure | Covers |
|---|---|
| `wicket.admit` | `IF @x IS NULL THROW`: refused |
| `wicket.admit_at` | `@x IS NULL OR @y IS NULL` in `BEGIN … END`: each refused, one with a NULL default, which makes it required too |
| `wicket.scan` | `ISNULL(@x, N'') = N''`: refused; `RAISERROR` of severity 10, a message: accepted |
| `wicket.check_zone` | nested tests whose every NULL path ends in `THROW`, or in `RAISERROR` of severity 16 and `RETURN`: refused |
| `wicket.admit_checked` | a guard inside `TRY` whose `CATCH` throws again: refused |
| `wicket.peek` | `IF @x IS NULL RETURN`: accepted |
| `wicket.log_then_admit` | a write before the guard: accepted |
| `wicket.admit_quietly` | a `CATCH` that swallows the guard's error: accepted |
| `wicket.warn_then_log` | `RAISERROR` of severity 16 that the procedure goes on past, to a write: accepted |
| `wicket.admit_default` | an assignment before the guard, and `@x < 0`, which is never TRUE for NULL: accepted |
| `wicket.count_passages` | an `OUTPUT` parameter, never refused, beside a refused one |

Its runs send NULL only where a call accepts it, since a call that fails returns nothing to check.
