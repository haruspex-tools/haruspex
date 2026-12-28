# `GO` with a count runs its batch that often

**Date:** 26 Dec 2026, and 27 Dec 2026 for `GO;`

**Decision.** `GO` is the client's to read, never the server's, and what follows it on its line is read in one place (`BatchSeparators`) for a folder's scripts, a
project's and a deployment's. It takes the count out before ScriptDom sees the text, with a space for each character, so every location is the script's own.

- **A whole number, with or without a `--` comment after it, is a count.** `GO 1` is `GO`, and every greater number is read alike: the batch runs more than once.
- **`GO 0` in a folder's or a project's script is refused**, with [HAR1001](../diagnostics/HAR1001.md) at the 0. The clients disagree about whether the batch runs.
- **`GO;` is a separator**, with or without white space or a comment, unless a client that doesn't take it for one would then deploy something else. That case has a section below.
- **A statement on the line of `GO`** starts the next batch in a project's script, since the build reads it so, if it starts with a keyword. In a folder's or a deployment's it is refused.
- **Anything else is refused too**, `GO x` and `GO 2;` among them, and so is a variable that nothing in the script sets (`GO $(times)`). A `/* … */` comment alone stays accepted: `GO` followed by one
  ends the batch in every reading of it, where `x` was read as part of the next batch. Both versions of `sqlcmd` object to it, but the server's parser takes it, and to refuse it would stop the run for a script whose
  reading isn't in question.
- **A `GO` after a `/* … */` comment on its line** is a separator with its count, as the server's parser and one version of `sqlcmd` read it. The other sends the line to the server, which refuses it. Where that comment starts on
  an earlier line, the parser refuses the script.
- **In a deployment script** any count is read, 0 and a variable's included, and `GO;` by the rule below. Anything else, `GO ;` included, leaves the script unread ([HAR1021](../diagnostics/HAR1021.md)), as a syntax error does.

**What `GO;` does.** Many projects end every batch with it. The build reads the script with ScriptDom, which takes a `GO` at the start of a line for a separator whatever follows, so in a project's script `GO;` is one always.
For a folder's and a deployment's script it depends on the client. Both versions of `sqlcmd` send `GO;` to the server as text, and so does SqlPackage: all that stands between one plain `GO` and the next is one
batch, across every `GO;` between them. For `GO ;` the ODBC `sqlcmd` refuses the script and the Go one drops the line, which joins the batches too.

- **If the joined text doesn't parse, it is read as a separator.** The server refuses that batch, so that client deploys none of it, and what is deployed at all was deployed by one that reads a separator. Most scripts are of this kind: no name can stand after `END`,
  after a `WHERE` or after a table's columns, and a second `CREATE PROCEDURE` can't stand in a batch.
- **If it parses, the server takes `GO` for a name, and what matters is what it names.** An alias of the last table changes nothing where nothing follows. Nor does the name of a transaction that begins or is
  committed. A call of a procedure `GO`, where the line comes first in its batch, is an error that the rest of the batch runs past, unless `XACT_ABORT` is on, which haruspex doesn't weigh in any batch. After `RETURN` it is a column, which the server refuses (207).
- **Elsewhere the script is refused**, with HAR1001 at the `;`, or HAR1021 in a deployment script, and the message says what the server reads. `SELECT 1` and `GO;` at the end of a procedure name its column `GO`. `EXEC dbo.h` and
  `GO;` pass `'GO'` as an argument. And after `CREATE PROCEDURE … FROM dbo.gadget` and `GO;`, whatever follows is in the procedure's body, up to the next `GO`: a `SELECT` there is a second result set, and an `ALTER TABLE` runs at every call. The same goes for what
  follows a dropped `GO ;`, for a batch after a `RETURN`, a `GOTO` or a `THROW` outside a module, which may skip it, and for a count after the last of them, which is then every part's.

It rests on ScriptDom taking whatever the server takes. If it refused a batch the server runs, haruspex would read a separator where the server read a name. Some 1,500 texts, a statement of nearly every kind and then `GO;`, were sent with `SET PARSEONLY ON`,
and the server took none that ScriptDom refused. `JoinedBatchObservationTests` repeats that for a statement of each common kind.

**What a batch that doesn't run once changes.** Nothing, for most of them: a definition made twice is refused the second time and the first stands, and a batch that drops a table and creates
it leaves the same table. Three things differ:

- **A check it validates isn't trusted again.** `WITH CHECK CHECK CONSTRAINT` in a batch whose count isn't 1 restores nothing. The first pass may leave a transaction open that then
  holds the second's, or an error in the second may end it early, and with 0 it never runs. The remedy is to put the statement in a batch of its own.
- **A transaction it leaves open is left open as often.** `BEGIN TRAN` with `GO 2` needs two commits, so nothing validated after it is trusted again. A batch that commits what it begins, the usual way to
  load rows, costs nothing. In a deployment script a `COMMIT` in a batch that may not run commits nothing.
- **A setting it changes at its end holds for the next pass.** Where a batch has a `"…"` before a `SET` that changes `QUOTED_IDENTIFIER`, or a `CREATE TABLE` before one that changes `ANSI_NULLS`, the
  second pass reads the text otherwise, or gives the table another setting. The script isn't read, with HAR1001 at the `"…"` or the table.

Two settings at the end of a repeated batch need no rule of their own, since each is taken to hold for all that is written after it, and nothing the batch itself validates counts. `SET IMPLICIT_TRANSACTIONS ON` makes the next pass begin a transaction that
nothing commits, so no later validation counts, even after a `SET` that turns it off. After a `USE`, the next pass runs in another database.

**What the clients do**, observed with the ODBC `sqlcmd` 18.7.1, the Go `sqlcmd` and, for a deployment script, SqlPackage 170.5.96, on 26 Dec 2026; and, for the rows with a `;`, on 27 Dec 2026 with the same and with a project built by
`Microsoft.Build.Sql` 2.3.0, against SQL Server 2025 CU10. No test runs one of them.

| After `GO` | A project's build | ODBC `sqlcmd` | Go `sqlcmd` | SqlPackage |
|---|---|---|---|---|
| `2`, `2 -- c` | refuses it | twice | twice | twice |
| `0` | refuses it | not at all | once, with an error | not at all |
| `2;` | refuses it | refuses the script | twice | the build refuses it |
| `2 3`, `2x`, `2 /* c */` | not tried | refuses the script | twice | not tried |
| `x` | refuses it | refuses the script | once, with an error | the build refuses it |
| `-1`, `'2'` | not tried | refuses the script | once, with an error | not tried |
| `/* c */` | not tried | refuses the script | once, with an error | not tried |
| `;`, `;;`, `; -- c`, `; /* c */`, next to it | a separator | sends the line | sends the line | sends the line |
| ` ;`, `/* c */;` | a separator | refuses the script | drops the line, with an error, and joins the batches | the build refuses it |
| a statement, after a `;` or not | a separator, then the statement | not tried | not tried | not tried |

An error in one pass stops neither the next pass nor the next batch. A project's build refuses any count in a script it builds (SQL46010), and accepts one in a deployment script. What the server
is left with is observed in `RepeatedBatchObservationTests`, which sends the batch twice, and in `JoinedBatchObservationTests`, which sends the joined text.

**In a query file** (28 Dec 2026) no client reads `GO`: the file's function sends the text to the server, which refuses a `GO` or takes it for a name. A file that ended with one was typed, and every
call of it failed (102). So a separator after the file's one batch, or before it, is left out of what is sent, by a project's rules for what a separator is, `GO;` included. After the batch, everything from the first
`GO` on is left out, comments too; before it, the `GO` becomes spaces, so that a position in the text sent is the file's. What is sent is then what is typed. A `GO` with a count greater than 1 asks for
more than one call does, so the file is refused, by [HAR1014](../diagnostics/HAR1014.md); the parser refused it before. After `FROM dbo.item` the server would take `GO` for the table's alias, and
haruspex still leaves it out, as `sqlcmd` does. A `GO` with a procedure's name after it, first in a file, is a call of that procedure to the parser and an error to `sqlcmd`; the call is typed and sent. Observed in `QueryFileSeparatorObservationTests`.

**Context.** ScriptDom knows no count. It refused `GO 2`, which scripts that load sample rows use, and it read `GO x` as a call of a procedure `x` in the next batch. But where `QUOTED_IDENTIFIER` changed at the same
`GO`, haruspex split the text there itself and dropped the rest of the line without a word ([decision 0112](0112-a-script-is-parsed-as-the-server-parses-each-batch.md)). So `y AS "x"` in a batch run
twice was a column where the server had made it a string.

**Alternatives.**

- **Refuse every count.** Sound, and it stops the run for a script that both clients run and that seldom changes a claim.
- **Read `GO 0` as one client does.** Either reading is wrong for the other. Doubting what the batch does would need a doubt for each kind of definition, for a form nobody needs in a file that is kept.
- **Write the batch out as often as it runs.** It gives the server's own order for a small count, and costs the count for a large one. Two passes would do for the settings, but not for the transactions.
- **Refuse every `GO;`.** Sound, and it stops the run for whole projects that build and deploy, and for a folder of one procedure to a file, where hardly any joined batch parses.
- **Read `GO;` as a separator everywhere, and say in the README that it is assumed.** Then a script that `sqlcmd` runs without an error can leave a procedure with another column, another argument or a second result set than haruspex says.
- **Join only the two batches beside a `GO;`.** The client joins them all, so `SELECT … FROM dbo.gadget` with two of them after it would be read as if the second weren't sent.
- **Accept `GO x`, as before.** Both clients report an error at it, so a script that holds one doesn't run as it is written.
