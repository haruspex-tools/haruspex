# A statement that assigns a variable it reads assumes no order

**Date:** 15 Dec 2026

**Decision.** A `SELECT` that assigns variables, an `UPDATE`, or a `MERGE` whose assignments read a variable the statement
assigns is read to a least fixed point, like a loop whose body is one pass of the statement. The state its expressions read
joins the state before it with what each pass leaves, until a pass changes nothing. Its filter, its `FROM` and its `OUTPUT`
read that state too. No order of the assignments within a row is assumed, and a variable the list assigns twice holds
either value after it. A statement that reads none of the variables it assigns is read once, as before, and so is a `SELECT`
of exactly one row whose assignments each read only variables no other assignment of its list sets, since on one row an
assignment's own expression is read before it assigns.

**Why.** Each row may read what an earlier assignment gave, in the same row or in an earlier one, and the order within a row
is not the same from one statement to another. Observed on SQL Server 2025 RTM-CU10 (`StatementFlowObservationTests`):

- A `SELECT` assigns left to right: `SELECT @a = NULL, @b = @a` leaves `@b` NULL, and the list in the other order leaves it as
  it was. `SELECT @a = 1, @a = @a + 10` leaves 11.
- An `UPDATE` assigns its variables left to right, and writes each column after all of them: `SET n = @v, @v = NULL` writes
  NULL in every row, the first included, although the column comes first in the list. A variable set from a column reads
  the row's value before the update.
- A `MERGE`'s `WHEN MATCHED THEN UPDATE SET` follows no order of its text: `SET @b = @a, @a = s.qty` gives `@b` the new `@a`. One
  chain of three ran in the reverse order, and another case followed neither the text nor its reverse. Its `WHEN NOT MATCHED`
  insert reads the variable as it was before the statement, though the update action changed it on earlier rows.
- In each, a row reads what the row before assigned, so `@s = @s + …` is a running total.
- A filter and `OUTPUT` read the variables as they were before the statement.

Microsoft's page for `SELECT @local_variable` says the server "doesn't guarantee the order of evaluation of the expressions",
and a plan may change what was seen. At the fixed point every value any assignment can give, from any value it may read, is in
the state, so by induction on the reads every value the statement can read is there too, whatever the order. That holds for
the filter and `OUTPUT` as well, since the fixed point holds the state from before the statement.

**What it costs.** Little. A variable read after another's assignment holds either value, where one order would give one:
`SELECT @a = NULL, @b = @a` claims `@b` may be NULL, which it is, and `SELECT @b = @a, @a = NULL` claims the same, where the
`SELECT` seen gives the value from before. A filter or `OUTPUT` that reads a variable the statement assigns may claim less than
what was seen, and so may a `MERGE`'s insert. JSON a variable builds from itself row after row is widened to unknown content, as in a loop. In the 13
public corpora, measured on the day, 111 statements are read to a fixed point, and no claim changes.

**Alternatives.**

- *Left to right within a row, and a fixed point only for the carry from row to row.* It is more precise for a `SELECT` and an
  `UPDATE`'s variables, but it rests on an order Microsoft disclaims. It is wrong for an `UPDATE`'s columns and for `MERGE`, so
  each statement would need an order of its own, each from observation alone.
- *The filter and `OUTPUT` read the state before the statement, as seen.* That keeps what a filter on a variable proves. It is
  sound only while the plan keeps evaluating them once, before the first row, which nothing guarantees, and the cases it helps
  are rare.
- *Every variable the statement assigns is read as its declared type, nullable, with its JSON and text facts dropped.* Simple and
  sound, but it costs a running total its non-null claim, and the fixed point usually settles in two or three passes.

**In the code:** `Walker.Settled`, called from `Walker.Select` and `Walker.Modify`; `Walker.ReadsWhatItAssigns`;
`Walker.ReadsAnotherAssignment`; `Walker.SetVariables`; `Walker.Widened`.
