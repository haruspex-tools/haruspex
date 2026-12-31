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

**What a method gives** is of the type in one table (`TypeMethods`), by the type it is called on, its exact name and how many arguments it has, and so is what a property gives (`(place).Lat`) and a call on the type itself
(`geography::Point(…)`). SQL Server refuses it as it refuses a column of that type, but for two things:

| Where | What | Error |
|---|---|---|
| `GROUP BY` | what reads no column of the query, such as `@g.STBuffer(1)`, as of any value | 164 |
| `ORDER BY`, and the one in an `OVER` | a `hierarchyid` that is a constant, such as `hierarchyid::GetRoot()`, or a method on one | 408, 5309, which haruspex doesn't say |

- **`FOR JSON` refuses a `geography` and a `geometry`** (13604), which is warned of where the server checks the document as it creates the module
  ([decision 0234](0234-what-else-sql-server-refuses-at-create-refuses-its-module.md)). A procedure's own document is checked only when it runs, so nothing is warned of there. Either way such a query with `WITHOUT_ARRAY_WRAPPER` writes nothing, and isn't warned of as several objects ([HAR2111](../diagnostics/HAR2111.md)). Neither is one with a
  method that a CLR value hasn't (6506), nor with a method that gives a spatial value on either type, called on a column of a source whose columns aren't known. A value of any other unknown type keeps the warning, such as what a function of another database gives, though it may have the name of such a method.
- **A CLR type of the project's own** may have methods too, and only its assembly says what they give. A number is written, and a value of the type itself is refused (13604). So nothing is warned of for a value of such a type, nor for what any method or property of one gives. A temporary table's column of a system's type is known by its declaration, so it isn't taken for one.
- **Left out:** a method that isn't there or has another number of arguments (6506, 174); an argument of a type the method doesn't take, before which a later error is named; a module with an aggregate of a CLR type, such as
  `geography::UnionAggregate(…)`, of which nothing is said; a property of a column written without brackets, `p.place.Lat`; a column that a method reads in a comparison of a grouped query's `HAVING`
  (8121), since the server works some comparisons out and it isn't followed which of these it does; and the type in the generated code, which stays unknown, since when each method gives NULL isn't
  observed. The methods of a project's own CLR type aren't in the source.

**Context.** The type of a CLR column was known, and lost beside a string and after a method. The refusals that rest on it were silent then, and a procedure that the server doesn't create was typed.

**What it rests on.** Observed on SQL Server 2025 and 2022 (`ClrValueObservationTests`), at levels 100 and 160 on both and at 170 on 2025: each CLR type beside each other type in either order, and each method, property and call on a type
in eleven places. The two versions agree on each.

**Alternatives.**

- *Say of such a value that its type may be the CLR one, and warn with "may".* The server refuses the module whatever the values are, so there is nothing to doubt.
- *Warn of 240 as well.* It is an error of its own, for every type, and a rule about CLR values is no place for it.
- *Give the types of the spatial methods alone.* Those are what `FOR JSON` asks about. The table has the others too, and each is a type that SQL Server gives.

**Reason.** A type haruspex knows shouldn't be lost where the server keeps it, and one table says when it does.

**In the code:** `OperandTypes.BesideClr`, `OperandTypes.Recursive`, `ClrMethodReads` and `TypeMethods`.
