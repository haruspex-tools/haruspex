# A query file's function sets `ANSI_NULLS` and `QUOTED_IDENTIFIER` on

**Date:** 16 Dec 2026

**Amends** [decision 0038](0038-the-callers-session-is-declared.md), which said both options are read from a module's source, as if
every object had one.

**Decision.** A query file's generated function sends `SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ` before the file's text, on
its first line, as `sp_executesql`'s statement. The file is read with both on, as before, and the function now makes that true of
every call, whatever the pool sets. The IR's `text` is still the file as written; only the string the function sends changes. A
file that begins with a statement SQL Server runs only first in a batch (`CREATE VIEW`, `CREATE PROCEDURE`, `CREATE FUNCTION`,
`CREATE TRIGGER`, `CREATE SCHEMA`, `CREATE DEFAULT`, `CREATE RULE`, and their `ALTER` and `CREATE OR ALTER` forms) is refused
([HAR1027](../diagnostics/HAR1027.md)). Such a file used to be read, its results unknown, and its function ran; with the options
before it, every call would fail. A caller that sends a query file's text itself must set both options, and the schemas' headers,
the README's list of assumptions and the database module's guide say so.

**Context.** A procedure keeps both options from its creation, so a project's definitions say what it runs with. A query file has
no creation: `sp_executesql` parses and runs its text under the session's options. With `QUOTED_IDENTIFIER` off `"code"` is the
text `'code'`, not the column, and with `ANSI_NULLS` off `c = @x` is true where both are NULL, so a row the types exclude comes back.
The `mssql` driver sets both on, but a pool may turn either off (`enableQuotedIdentifier`, `enableAnsiNull`), and then the claims
were false.

Observed through `sp_executesql` on SQL Server 2025
(`SessionObservationTests.The_options_a_query_file_is_sent_with_decide_its_parse_last_only_for_the_call_and_move_no_line`):

- A `SET QUOTED_IDENTIFIER` at the start of the batch decides how the rest of it is parsed, and `SET ANSI_NULLS` how it runs.
- Neither outlasts the call, so nothing reaches the pooled connection's next request.
- On the first line, the two statements move no line an error names, uncaught or through `ERROR_LINE()`. On a line of their own,
  every line would move down by one.
- `@@ROWCOUNT` read before the file's first statement is 0, not the caller's last count. Nothing is claimed of its value there.
- A statement that must start a batch fails after them (error 111), which is why such a file is refused.

**Alternatives.**

- *Declaring the two options in the config file's `session`*, unknown unless declared, as the other session options are. A file with
  nothing declared would then be walked with `ANSI_NULLS` off, so every `c = @x` would lose what `=` proves, and every double-quoted
  token would be unknown: worse output for nearly every user, whose driver sets both on, to cover the few whose pool turns one off.
  It could still be added for callers who send the text themselves and can't set the options; nothing here would be undone.
- *Leaving it to the documentation.* The claims would stay false for a pool that turns either option off, though the function can
  make them true at no cost.
- *Sending the two statements on a line of their own.* It is plainer to read, but every line an error names would be one past the
  file's.

**Reason.** The function is haruspex's own, so it can make the assumption true rather than state it. Two statements on the first
line cost nothing a caller can see except `@@ROWCOUNT` before the first statement, and a file that begins with a definition, which
belongs in the project.

**In the code:** `MssqlPrinter.QueryOptions` in `Haruspex.Emit.Mssql`; `QueryFileReader.MustStartBatch` and
`SourceCodes.QueryMustStartBatch` in `Haruspex.SqlServer.Sources`; `IrSourceText.QueryOptions`, which each schema's header says.
Observed: `SessionObservationTests`; through the driver with each option turned off by the pool, `MssqlFunctionTests`.
