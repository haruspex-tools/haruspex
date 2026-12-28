# A query file SQL Server refuses to run is warned of

**Date:** 28 Dec 2026

**Decision.** A query file that SQL Server surely refuses to run gets HAR2109, as an object it refuses to create does. Its function sends the file through `sp_executesql`, and the server compiles
the whole text before it runs any of it. So what refuses a procedure of the same text refuses every call, after a `RETURN` too. The message names the first error the server gives. It stands at the refused
statement, or at the file's start for what the server refuses as it parses the text. The file's results are unknown with the reason they had, and no exit code changes: HAR2109 is a warning.

**What was compared.** The procedure bodies of the tests of refusals, at levels 100 to 170, were each run as a file: 74,874 of them. The server refuses 46,496 as procedures, and it refused every one of those as a file before
anything of it ran, 46,468 with the same first error. A database that makes parameters of every literal gives the same counts. The other 28 have three causes, and none is a warning with a wrong error:

- **`RETURN` with a value** (24, three bodies at eight levels): 178 comes first in a file. Its reader refuses such a file already, by [HAR1017](../diagnostics/HAR1017.md).
- **A statement's own `FOR XML AUTO` without a table, before the refused statement** (3): 6800 comes first. It is checked in a file, as below.
- **A call of a scalar function that reads a missing table** (1, at level 170): 208 comes first, as the server puts the function's body into the statement. Nothing is said of any text that calls a scalar
  function ([decision 0260](0260-a-refusal-is-said-only-over-what-the-server-surely-creates.md)).

**What the warnings say.** The same tests' procedures were read as files by haruspex too, and each file it warns of was run: 158,198 of them. The server refused every one before anything of it ran, 157,361 with the error the
message names. For the other 837 it gives another first, such as 206 before 5335 where the types of a set operation clash, and the procedure of the same text has the same warning and the same first error. They are gaps in the
checks themselves (`ComparedTypeObservationTests`, [decision 0257](0257-strings-whose-collations-conflict-refuse-their-module.md)), not of files.

**What refuses a file and not a procedure.** Four kinds of statement are created in a procedure and fail as they run, but refuse a file:

- **Its own `FOR JSON` or `FOR XML`**, the document it returns (13600, 13601, 13603, 13605, 6800, 6801, 6809, 6810, 6829, 6852 and others). The checks were there for a document in a subquery, so a file is warned of these as well. `FOR JSON AUTO` on a
  set operation isn't checked, so nothing is said of it. The results of such a file are what they were before; only the warning is new.
- **A write through a CTE or view that can't take it** (4403, 4405, 4406, 4426, 4427). It isn't checked.
- **A fault in a table it creates**, by `CREATE TABLE #t` or `SELECT … INTO` (2705, 529). It isn't checked.
- **A hint its plan can't follow** (307, 308, 362, 8622), such as `WITH (INDEX(name))` where there is no such index, or a join hint without an equality. A procedure is planned when it's called, and a file before any of it runs. It isn't checked.

The server goes through a file statement by statement, so an earlier one of these gives its error first, and a later one doesn't. Before the refused statement only kinds of statement that were seen to be refused alike in both may
stand (`RefusedFiles`): a query, a write of a table named outright, a call, and those that set variables, branch, print, raise or end a transaction. After any other, after an own `FOR JSON` or `FOR XML`, and after a hint that isn't a lock's, `RECOMPILE`, `MAXDOP` or `FAST`, nothing is said. A hint of the refused statement's own comes after its error.

**Where else nothing is said:**

- **After a `SET PARSEONLY ON`, wherever it stands.** The server only parses the file; the call succeeds and returns nothing.
- **With `QUOTED_IDENTIFIER` or `ANSI_DEFAULTS` turned off, where the file has something in double quotes.** That is a string to the server and a name to haruspex.
- **With a `SET SHOWPLAN_ALL`, `SHOWPLAN_TEXT` or `SHOWPLAN_XML`.** The server refuses that first (1067).
- **After a `USE`.** The names are looked for in another database, as the statement runs. A statement before the `USE` is warned of.
- **Where a parameter's type may be missing or isn't valid.** The server looks at the parameters before the text (2715, 131).
- **Where the file names a column the server can't find.** Its error (207) may come first; HAR2110 or the unknown says so. After a statement whose own `FOR JSON` or `FOR XML` is refused, the server gives that error alone, so HAR2110 says "error 207, unless it finds another error first".
- **Where the statement names something that may not be there.** The server leaves that statement until it runs, in a file as in a procedure.

`SET NOEXEC ON` and `SET FMTONLY ON` change nothing: they take effect as they run, after the file is compiled.

A parameter is declared to the call with the type haruspex gives it, so `@p % 2` is refused in a file for the type its walk read. One whose type isn't decided leaves the types over it unknown, and nothing rests on it.
What only a view or an inline function is refused for (4506, 4511, 4514) isn't asked of a file: `SELECT 1 AS a, 2 AS a` runs.

A file that `GO` splits is refused before any of this, by [HAR1014](../diagnostics/HAR1014.md), as the server would refuse it (102), and a `GO` around its one batch isn't sent
([decision 0259](0259-go-with-a-count-runs-its-batch-that-often.md)).

All observed: `QueryFileRefusalObservationTests`, and `RefusedModules.Compared`, which sends each statement it compares as a query file too.

**Context.** The results of a refused file were unknown, with the reason, and the run ended with a note among all the others. A procedure with the same fault had a warning.

**Alternatives.**

- **A code of its own.** The error, its remedy and the conditions are HAR2109's, and a project that turns that warning off means both.
- **An error, which would stop the run.** The rest of the module is sound, and haruspex reports a refused procedure as a warning.
- **Check writes through a CTE and temporary tables too.** Each needs rules of its own for a fault rarely left in a file, since its first call fails.
- **Warn wherever a refusal is found, whichever error comes first.** The file is refused all the same, but the message would name an error the server doesn't give.
