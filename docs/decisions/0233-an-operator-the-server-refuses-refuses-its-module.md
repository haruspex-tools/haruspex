# An operator the server refuses refuses its module

**Date:** 21 Dec 2026

**Decision.** Where an operator doesn't take its operands' types, SQL Server refuses the whole module when it is created, so nothing of
the module is typed: what reads it is unknown, and it gets [HAR2109](../diagnostics/HAR2109.md) where the refusal is sure, by the
rule of [decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md). A pair of types is refused only where it was
observed to be, from a table held to the server's over every pair, and only where both operands' types are known exactly. Everything
else an operator is unknown for stays "not modelled", and says nothing of the module.

**Context.** `SELECT 1 AS one, f % 2 AS x` was typed with `one` an int and `x` unknown. The server never creates that procedure (402),
so `one` was a claim about a result set nobody will see. An operator's unknown could mean either that the server refuses the pair or
that haruspex hasn't modelled it, and nothing told the two apart.

**The table** (`OperandPairs`, Semantics). Every built-in type beside every other and beside the `NULL` literal, both ways round, under
`+ - * / % & | ^ << >> || = <> < <= > >= LIKE`, and under a sign and `~`. Observed on SQL Server 2025 and written from the observation by
a script; `OperandPairGridTests` compares each of its 27,495 forms with the server, at 100, 110, 160 and 170.

- The types fall into 25 classes that answer alike. The answers follow no short rule: `time` differs from `date`, and `varchar(max)` from
  `varchar(n)` beside `json`. So it is a table.
- It is the same from 110 to 170. At 100, `+` and `-` give other errors for some pairs, which have a grid of their own. A level above 170
  is read as 170, by [decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)'s
  rule. Below 100 nothing was observed, and nothing is said. With no level known, a pair is refused only where every level refuses it.
- `IN`, `BETWEEN`, a quantified comparison, a simple `CASE` and `NULLIF` answer as `=` or `<` does. `IS [NOT] DISTINCT FROM` does too, but
  takes two `xml` or two `json` values. A minus before a string or binary literal, or an ODBC date, timestamp or GUID literal, is refused with an error of its own (403),
  as the text is parsed ([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A compound assignment, `x op= e`, answers as `x op (e)`.

**An operand's type** (`OperandTypes`, Inference) is known only for the forms listed there, each checked as the type haruspex takes it for:
`OperandTypeObservationTests` puts each beside eight operands that between them tell every class apart. What isn't listed is unknown. In
particular, unknown are:

- a string or a binary value beside a number or a date under an arithmetic operator, whose result isn't modelled;
- a `hierarchyid`, `geometry` or `geography`: haruspex doesn't model these types ([HAR2007](../diagnostics/HAR2007.md)), so though the table has their
  answers, no operand of one is refused yet;
- what an operator gives of one `NULL` and a value with a type;
- any column of a `PIVOT` or an `UNPIVOT`;
- a sign inside a chain of products, `a * -b * c`, which the server reads as `a * -(b * c)`;
- a column of a view or function that takes part in a cycle, so that the answer is the same whichever module is asked about first.

A column that is only `NULL`, through a derived table, a `VALUES` list, a set operation or a CTE, is the `NULL` literal, as it is to the server
(`BareNull`). A view, an inline function, a scalar subquery and a recursive CTE give it as an `int`.

**Where it is looked for** (`ExpressionsAtCreate`, Inference). Everywhere in a view, function, procedure, trigger or query file that the
server binds when it creates the module: each clause of each query and write, each condition, and the expressions of `SET`, `DECLARE`,
`PRINT` and `RETURN`, reached or not; and a table variable's or return table's computed columns, `CHECK`s and `DEFAULT`s. Not in dynamic SQL or in a body's
`CREATE TABLE`, which the server leaves until they run. A table of the schema that holds a refused operator isn't created, so a module over it isn't surely
refused for anything ([decision 0225](0225-an-object-sql-server-refuses-to-create-is-warned-of.md)); the table itself gets no warning. Each check is an
`ICreateCheck`, given each node with its scope, so another check of expressions needs no walk of its own.

**The order.** The server reports one error first, and so does the warning (observed: `RefusedOperatorObservationTests`, which compares
whole modules with the server). An operand's own refusal comes before the operator's, and of two operands the left's. A list after `IN`
is checked from its last value. Decision 0232's order gains:

- in an `UPDATE`: `FROM`, `WHERE`, `TOP`, `SET`, `OUTPUT`; in a `DELETE` the same without the `SET`;
- in an `INSERT`: its query or values, `TOP`, `OUTPUT`;
- in a `MERGE`: `USING`, `ON`, the conditions of `WHEN MATCHED`, `WHEN NOT MATCHED` and `WHEN NOT MATCHED BY SOURCE`, `TOP`, a column
  set twice (264), the `INSERT`'s values, the `UPDATE`'s in the same order, `OUTPUT`, however they are written. One that takes an action twice for one `WHEN` is
  refused as it is parsed (10714), before anything else;
- in a table's definition: its computed columns, then its `DEFAULT`s and `CHECK`s as they are written.

**The advice** is worked out from the same table and `ConversionChart`: convert one operand where some conversion of one is enough, both
where it takes both, and otherwise write it without the operator.

**Left out.**

- **Which of several refused values a `MERGE` writes comes first.** Where the `INSERT` and the `UPDATE`s write the same column the order is the one above. Where they
  write different ones the server's depends on which columns each writes and on whether an assignment is compound (observed:
  `Which_of_two_refused_values_a_merge_writes_comes_first_depends_on_the_columns_written`), and
  the warning may name another of them than the server does. The module is refused either way.

- **A CTE that nothing in the statement reads** is refused for that (422) before what it holds. Where it also holds a refused operator, the
  warning names the operator's error; the module is refused either way.
- **A function's arguments, and `DISTINCT` and `ORDER BY` of a type that can't be compared**:
  [decision 0235](0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md) adds them.
- **A `CAST` or `CONVERT` between types that don't convert** (529): [decision 0235](0235-an-expression-sql-server-refuses-for-its-type-refuses-its-module.md) adds it.
- **A value stored in a column or variable that can't hold it** (257, 206), `+=` and `-=` included:
  [decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md) adds it.

**Alternatives.**

- *Say "refused" in each operator's typing.* The typing answers with what it models, so each rule would need a second answer for what it
  doesn't, and the comparisons, which are typed nowhere, would still be missed.
- *Ask the typer for the operands' types.* Its types are upper bounds in places, such as a string's length, and depend on the flow of
  control. A refusal needs the type the server gives the expression, whatever runs before it.
