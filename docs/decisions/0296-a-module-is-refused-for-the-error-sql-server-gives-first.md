# A module is refused for the error SQL Server gives first

**Date:** 31 Dec 2026

**Decision.** A module that uses a variable it doesn't declare is refused (137, or 1087 for a table variable), as SQL Server refuses it. So is one that declares a variable as
`text`, `ntext` or `image` (2739), and one whose `SET` names a column of another source than what it writes (4104) or whose `MERGE` writes to a recursive CTE (4417), and one that stores a binary and a `datetime` added together in a binary (257).

**Context.** Such a module was given a type by haruspex. Where it also found another fault, it named that one, though the server gives 137 first. The first error the server gives is the one its user sees, so that is the one to name where it is known. Since 1 Jan 2027 no message says that its number is the first
([decision 0305](0305-a-warning-s-number-is-the-error-of-what-it-names.md)); what follows is the order haruspex keeps to.

**A variable that isn't declared.** The server finds it as it parses the text: in every place a variable may stand, reached or not, over a missing table too, and before anything found as the module is bound
(observed: `UndeclaredVariableObservationTests`). Among the parser's own errors it comes by its place in the text. The error of an action a `MERGE` takes twice (10714) or a variable it sets beside a column (10723) comes
where that clause ends. Where the parser finds two faults it gives both, so 137 is given though haruspex may miss one before it, such as `LEN(1, 2)` (174).

A name is declared from the end of its `DECLARE` statement to the end of the text, so `DECLARE @a int, @b int = @a` is refused, and a `DECLARE` in a branch never taken counts.

**Where nothing is said of one.**

- A name that may be a declared one's by the server's collation, by case, width or otherwise. The server creates a procedure that declares `@ａ`, in full width, and reads `@a`. No project records that collation, so
  `NameComparison.Server.May` is asked of every name declared before.
- The name of an `EXEC`'s argument, `EXEC p @a = 1`, which is the callee's.
- A name in a query file, which is a parameter of it.
- A scalar variable read as a table, or a table variable as a scalar, which the server refuses too (1087, 137).
- `sql:variable("@a")` in an XQuery (9501), and `@@a`, which names no system function (137).

**A variable of `text`, `ntext` or `image`,** or of an alias of one, is refused for its `DECLARE` alone, whether or not anything reads it (observed: `RefusedVariableTypeObservationTests`). The server looks at the types of a module's
parameters and variables after it has parsed the text and before it binds anything, so over a missing table too. It takes them in their order, so a type that isn't there (2715) comes first where it is declared first, and
a table variable's columns come after every variable. Where a type declared before may be refused, the server may give that error before 2739. A parameter, a column and a `CAST` may have such a type.

**A `SET` that names a column of another source,** `UPDATE dbo.k SET o.v = 1`, is refused whatever it stores, whether `o` is a source of the `FROM` or none (observed: `SetOfAnotherSourceObservationTests`). The server looks for
the names of a `SET` in their order, after the `FROM` and the `WHERE` and before it looks at any value, a column set twice (264) or whether the target takes the write. In a `MERGE` the conditions and the columns of the `INSERT`
come first. A write is known by its alias, or by its own name without one, so `UPDATE dbo.k SET k.v = 1 FROM dbo.k AS q` is created.

Nothing is said where the first name may be a column's of the target, whatever its type: `x.v` is refused for another error where `x` is `xml` (227) or a CLR type (6592), and `g.STSrid` is created. Nor is anything said of a
name of four parts, whose first may be the database's own, or of one the collation may take for the target's. After one of these, or after a column that isn't there (207), a later error is still said. So is
4104 where the statement reads a table `FOR SYSTEM_TIME`, though the server first refuses one that has no history (13544).

An empty part is no schema, so `UPDATE dbo.k SET .k.v = 1` is created, and `.o.v` and `.v` are refused. An `INSERT … VALUES` that reads a column of its target is refused with 4104 as well, which haruspex doesn't look for.

**A `MERGE` into a recursive CTE** is refused after what it reads and before its `ON`, so before every fault of its actions and its `OUTPUT` (observed: `RecursiveTargetObservationTests`). Through a second CTE that reads the
recursive one, it is created. A fault of the CTE itself comes first, and haruspex doesn't look for all of those: columns of two types (240) or no `UNION ALL` (252), for example. An `UPDATE`, `DELETE` or `INSERT` into a recursive CTE is refused too, which haruspex doesn't look for.

**A binary and a `datetime` or `smalldatetime`,** added or subtracted, give the date's own type, which no binary stores without a `CAST` (257; observed: `BinaryAndDateTimeObservationTests`). The type wasn't known to haruspex, which
said nothing of `SET @b += @when`. The dates of other types are refused beside a binary for the operator (402, or 8117 at level 100), which it said already.

**Alternatives.** Naming any error of the module would be true, but the server's own first one is known here.
