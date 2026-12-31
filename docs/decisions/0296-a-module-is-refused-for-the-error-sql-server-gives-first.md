# A module is refused for the error SQL Server gives first

**Date:** 31 Dec 2026

**Decision.** A module that uses a variable it doesn't declare is refused (137, or 1087 for a table variable), as SQL Server refuses it. So is one that declares a variable as
`text`, `ntext` or `image` (2739).

**Context.** Such a module was given a type by haruspex. Where it also found another fault, it named that one, though the server gives 137 first. A number the server doesn't give is an untrue claim, and it sends the reader to the wrong line.

**A variable that isn't declared.** The server finds it as it parses the text: in every place a variable may stand, reached or not, over a missing table too, and before anything found as the module is bound
(observed: `UndeclaredVariableObservationTests`). Among the parser's own errors it comes by its place in the text. The error of an action a `MERGE` takes twice (10714) or a variable it sets beside a column (10723) comes
where that clause ends. Where the parser finds two faults it gives both, so 137 is said firmly though haruspex may miss one before it, such as `LEN(1, 2)` (174).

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
a table variable's columns come after every variable. Where a type declared before may be refused, 2739 is said with "unless it finds another error first". A parameter, a column and a `CAST` may have such a type.

**Alternatives.** Saying another error with "unless it finds another error first" would be true, but the server's own error is known here.
