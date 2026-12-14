# Only number 1 of a numbered procedure is read

**Date:** 14 Dec 2026

**Decision.** A procedure's name means its number 1, and haruspex reads no other number.

- *A definition of any other number is passed over*, however it is made (`CREATE`, `CREATE OR ALTER` or `ALTER PROCEDURE dbo.p;2`)
  and wherever it is: a folder's script, a project's, a deployment script, a package. It is never a definition of `dbo.p` or a
  change to it. What its body does to tables (a check it turns off, a key it drops) is still read, since it may run.
- *Each is a warning*, [HAR1025](../diagnostics/HAR1025.md), and the run goes on. Where the source defines no number 1, the message
  adds that nothing is known of the procedure and that it has no function. It is said once every script is read, as any of them may
  define number 1. Nothing is said of another database's.
- *A call of any other number is unknown* (`missing-procedure`), and says which number it runs. It names no procedure, so results
  declared for `dbo.p` don't stand in for `dbo.p;2`'s. `WITH RESULT SETS` on the call still gives its results, since the server
  enforces it. `sp_executesql` by any number runs the text it is given, so it stays `dynamic-sql`.
- *A procedure with another number beside it is numbered* (`Procedure.Numbered`), as one written `;1` is, so results declared in
  the SQL on its name are refused ([decision 0152](0152-a-procedure-s-results-may-be-declared-in-the-sql.md)): the property is on
  the whole group.

A package names another number's element after its group (`[dbo].[p].[2]`) and number 1's as any procedure's, whether it was built
or extracted. So the element's name gives the number, which is all there is for an encrypted one in an extract.

**What the server does**, observed on SQL Server 2025 (`NumberedProcedureObservationTests`).

- `dbo.p`, `dbo.p;1` and `dbo.p;01` are one procedure, whichever it was made as. A call of `dbo.p` runs number 1 whatever other
  numbers there are.
- A call of `dbo.p;2` runs number 2, with its own parameters, result sets and return value.
- Each number is altered alone, and `DROP PROCEDURE dbo.p` drops them all.
- Number 2 can't be created without number 1 (2730), so a source that holds it alone is missing something.
- `[dbo].[p;2]` is an ordinary name.

**Context.** The number was passed over and only the name read. A source with only `CREATE PROCEDURE dbo.p;2` described `dbo.p` with
number 2's parameters and results. `ALTER PROCEDURE dbo.p;2` after `dbo.p` in one script replaced number 1's shape, and
`EXEC dbo.p;2` was typed as number 1. Each was silent and wrong. Two `CREATE`s, `dbo.p` and `dbo.p;2`, were an object defined twice
(HAR1002), which stopped the run.

**Alternatives.**
- *Keep HAR1002 where the source holds both.* It isn't true that one object is defined twice, and it would stop every procedure of
  the database for one. An extract of a database with a numbered procedure couldn't be read at all. The maintainer chose the warning.
- *Read every number, as a procedure of its own.* It needs a name for each in the IR, the config file and the generated module,
  which nobody has asked for.
- *Pass the others over with a note.* A function that isn't generated, or a caller whose results become unknown, deserves more than
  a note.
