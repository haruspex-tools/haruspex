# A value of a CLR type keeps its type

**Date:** 31 Dec 2026.

**Decision.** A `geography`, `geometry` or `hierarchyid` beside a string, a binary value or `NULL` gives its own type, in a `CASE`, `COALESCE`, `IIF` or `CHOOSE`, a `VALUES` list and a set operation. What SQL Server
refuses a column of that type for refuses the value too, so `SELECT DISTINCT COALESCE(place, 'x')` is warned of (421).

| The other value | Result |
|---|---|
| a `char`, `varchar`, `nchar` or `nvarchar`, a `binary` or `varbinary`, of any length, or `NULL` | the CLR type |
| any other type, another CLR type included | refused (206) |

- **A `CHOOSE` takes its values' type** only where that is a CLR type. Of its other types, haruspex says no more than it did.
- **A recursive query's column** must be of one type in each part (240), a string beside a CLR value or an `xml` included, an error that haruspex doesn't say. So where one part gives a CLR type or an `xml`, the column has
  a type only if every part is known to give that one.

**Context.** The type of a CLR column was known, and lost beside a string. The refusals that rest on it were silent then, and a procedure that the server doesn't create was typed.

**What it rests on.** Observed on SQL Server 2025 and 2022, each CLR type beside each other type in either order (`ClrValueObservationTests`), at levels 100 and 160 on both and at 170 on 2025. The two versions
agree on each.

**Alternatives.**

- *Say of such a value that its type may be the CLR one, and warn with "may".* The server refuses the module whatever the values are, so there is nothing to doubt.
- *Warn of 240 as well.* It is an error of its own, for every type, and a rule about CLR values is no place for it.

**Reason.** A type haruspex knows shouldn't be lost where the server keeps it, and one table says when it does.

**In the code:** `OperandTypes.BesideClr` and `OperandTypes.Recursive`.
