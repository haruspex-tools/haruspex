# `GO` with a count runs its batch that often

**Date:** 26 Dec 2026

**Decision.** `GO` is the client's to read, never the server's, and what follows it on its line is read in one place (`BatchSeparators`) for a folder's scripts, a
project's and a deployment's. It takes the count out before ScriptDom sees the text, with a space for each character, so every location is the script's own.

- **A whole number, with or without a `--` comment after it, is a count.** `GO 1` is `GO`, and every greater number is read alike: the batch runs more than once.
- **`GO 0` in a folder's or a project's script is refused**, with [HAR1001](../diagnostics/HAR1001.md) at the 0. The clients disagree about whether the batch runs.
- **Anything else is refused too**, `GO x` and `GO 2;` among them, and so is a variable that nothing in the script sets (`GO $(times)`). A `/* … */` comment alone stays accepted: `GO` followed by one
  ends the batch in every reading of it, where `x` or `;` was read as part of the next batch. Both versions of `sqlcmd` object to it, but the server's parser takes it, and to refuse it would stop the run for a script whose
  reading isn't in question.
- **A `GO` after a `/* … */` comment on its line** is a separator with its count, as the server's parser and one version of `sqlcmd` read it. The other sends the line to the server, which refuses it. Where that comment starts on
  an earlier line, the parser refuses the script.
- **In a deployment script** any count is read, 0 and a variable's included. Anything else leaves the script unread ([HAR1021](../diagnostics/HAR1021.md)), as a syntax error does.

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

**What the clients do**, observed with the ODBC `sqlcmd` 18, the Go `sqlcmd` and, for a deployment script, SqlPackage 170.5.96. No test runs one of them.

| After `GO` | ODBC `sqlcmd` | Go `sqlcmd` | SqlPackage |
|---|---|---|---|
| `2`, `2 -- c` | twice | twice | twice |
| `0` | not at all | once, with an error | not at all |
| `2;`, `2 3`, `2x`, `2 /* c */` | refuses the script | twice | not tried |
| `x`, `-1`, `'2'` | refuses the script | once, with an error | the build refuses `x` |
| `/* c */` | refuses the script | once, with an error | not tried |

An error in one pass stops neither the next pass nor the next batch. A project's build refuses any count in a script it builds (SQL46010), and accepts one in a deployment script. What the server
is left with is observed in `RepeatedBatchObservationTests`, which sends the batch twice.

**Context.** ScriptDom knows no count. It refused `GO 2`, which scripts that load sample rows use, and it read `GO x` as a call of a procedure `x` in the next batch. But where `QUOTED_IDENTIFIER` changed at the same
`GO`, haruspex split the text there itself and dropped the rest of the line without a word ([decision 0112](0112-a-script-is-parsed-as-the-server-parses-each-batch.md)). So `y AS "x"` in a batch run
twice was a column where the server had made it a string.

**Alternatives.**

- **Refuse every count.** Sound, and it stops the run for a script that both clients run and that seldom changes a claim.
- **Read `GO 0` as one client does.** Either reading is wrong for the other. Doubting what the batch does would need a doubt for each kind of definition, for a form nobody needs in a file that is kept.
- **Write the batch out as often as it runs.** It gives the server's own order for a small count, and costs the count for a large one. Two passes would do for the settings, but not for the transactions.
- **Accept `GO x`, as before.** Both clients report an error at it, so a script that holds one doesn't run as it is written.
