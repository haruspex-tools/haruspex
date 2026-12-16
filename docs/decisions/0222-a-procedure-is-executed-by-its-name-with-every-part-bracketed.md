# A procedure is executed by its name with every part bracketed

**Date:** 16 Dec 2026

**Decision.** A generated function executes its procedure by a name with every part in brackets, each `]` in a part doubled:
`request.execute('[sales].[get_order]')`, `request.execute('[my lab].[two words]')`. The parts are the IR's id split by the IR's own
bracket rule (a part that holds a dot or a bracket, and in an id one that is empty or ends with a space, is written in brackets,
each `]` doubled), so the IR keeps one `id` string. An id
that doesn't split into one to four parts, which only a hand-written IR holds, is refused ([HAR5207](../diagnostics/HAR5207.md)).
The id itself stays as it is in the function's comment and in its errors. A table type is still sent by its schema and name apart,
without brackets, and a query file still runs through `sys.sp_executesql`.

**Context.** The IR's rule brackets a part only for a dot or a bracket, or a space at its end, which is less than T-SQL needs, so
the module sent
`'lab.two words'`. mssql 12.7.14 checks a procedure's name before it sends anything, and takes a bare part only of letters, digits,
marks, connector punctuation, `@`, `#` and `$`. Observed against SQL Server with the pinned driver, over 56 names:

- **Bracketed**, every name reached its own procedure: a space, a quote, a hyphen, a semicolon, a dot, `[`, `]`, `"`, a tab, a new
  line, a leading and a trailing space and an emoji, in the schema and in the name. `[lab].[p;2]` reached the procedure named
  `p;2`, not number 2 of `p`.
- **As the id writes them**, a space, a quote, a hyphen, a semicolon, `"` or an emoji in either part was refused on every call with
  `EINJECT` ("Procedure names may only contain identifier characters"), while `generate` succeeded. Some forms were worse than
  refused: `lab.a..b` reached the server as a linked server's name (7202), a bare dot read the first part as a database (911), and
  a schema with a leading space reached the server without it, since the driver trims the whole name.
- **A table type** is sent by its schema and name as two fields of the call, which the server reads as they are: every one of the
  same names arrived, and bracketed they were not found (2715). The driver doesn't check a table type's column names on this path,
  and the server matches columns by place.

Observed through the generated functions, over Zod and Valibot:
`A_procedure_whose_names_hold_awkward_characters_is_called_through_its_function`.

**Alternatives.**
- *Bracket only a part that needs it*, one the driver's bare pattern or T-SQL's rule for a regular identifier refuses, so that
  most modules keep `'sales.get_order'`. It would restate two parsers' rules in the emitter, which a later driver could change;
  every part bracketed holds under both, and is one rule with no judgement of which names need it.
- *Carry the schema and the name apart in the IR*, as a table type does. Cleaner, but a change to the format for a string the
  emitter can already split one way only.
- *Bracket the id where it is made* (`ObjectName`). The id is a claim the IR keeps and other tools read, and the IR's rule is the
  format's, whatever the dialect quotes with; how the driver wants a name is the module's business.

**Reason.** A function that compiles and is refused on every call claims what it doesn't do. Brackets are T-SQL's general
quoting, which the driver accepts for any part and the server reads back to the same name.

**In the code:** `ProcedureNames` and `FunctionPlanner.Plan` (the database module), `MssqlPrinter.Function`; `MssqlEmitterTests`
and `AwkwardNamesTests`; observed in `MssqlFunctionTests`.
