# SQL that is too deep is an error

**Date:** 29 Dec 2026

**Decision.** Every run of haruspex has a stack of 256 MB, on every system. SQL more than 25,000 levels deep is refused before it is parsed, and so is a chain of objects that use each other whose levels add up to more
([HAR1028](../diagnostics/HAR1028.md)). A YAML document more than 64 arrays and objects deep is refused too ([HAR3117](../diagnostics/HAR3117.md)). The exit code is 1, as for any error in the input.

**Context.** ScriptDom's parser, its visitors and haruspex's own readers call themselves once for each level of the tree. A chain such as `a AND b AND c` is a tree as deep as it is long. A stack that overflows ends a .NET process: no
`catch` runs, so there is no message. The stack was the system's: 1.5 MB on Windows, usually 8 MB elsewhere. So one project was read on one system and ended the process on another, at between 300 and 3,000 levels in 1.5 MB, and SQL Server accepts
20,000 `AND`s.

**The stack** is a thread's of its own (`HaruspexCli.StackBytes`), so it doesn't depend on the system, on how the program was started or on a setting of the machine's. It is address space: memory is used as the stack grows into it.

**The limit** comes from what each construct takes, measured by the smallest stack that holds it. The most is about 5 kB a level (a `WHILE` whose statement is another, and a derived table in a derived table), and most take between 1 and 4, so 25,000 levels take less than half of the stack. The rest is for a build that
isn't optimised, and for a construct that takes more than any measured.

**The count is of tokens** (`SqlDepth`), before the parser, since the parser would overflow first. Counting makes no call for each level. It must never be too low, so what isn't surely the end of a chain is taken to
continue it, and a test compares it with the tree of every script in the tests. Every parser haruspex makes is a `SqlParser`, which counts, and a test finds any other.

**Chains of objects** can't be counted in one script, as each reading starts another's. They are found from the names in every body, before inference (`ObjectChains`). Objects that reach each other count as all of them together.
The names are read without deciding what each means, so a chain may be counted longer than it is. A call in a string (`EXEC (N'EXEC dbo.p1')`) isn't followed, so it adds nothing.
As a second guard, for a chain the count might miss, each reading of an object asks the runtime whether enough stack is left. Where it isn't, the run ends with a message and exit code 3.

**Considered.**

- **Rewriting each reader without calls.** The parser and its visitors are ScriptDom's, so it would cure only half.
- **Asking the runtime alone**, at each call. It can't be asked inside the parser, the answer would depend on the system, and what was read so far would have to be given up everywhere it can be asked.
- **Joining a chain of one operator into a list**, which would let any length be read. The parser makes the tree before haruspex sees it.
- **No limit, with a larger stack.** Any stack has SQL that overflows it, and then there is no message.
- **HAR1001 for it.** That says the SQL is wrong, and it may be right.

**For YAML** the limit is the depth to which .NET reads JSON unless told otherwise. A document in JSON that is deeper was refused already, and YAML is read into JSON.
