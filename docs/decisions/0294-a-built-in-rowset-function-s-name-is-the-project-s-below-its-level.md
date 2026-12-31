# A built-in rowset function's name is the project's below its level

**Date:** 30 Dec 2026.

**Decision.** `STRING_SPLIT` and `OPENJSON` need compatibility level 130, `GENERATE_SERIES` 160, `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` 170. A bare call of one of them is read by what SQL Server runs.

| The level | The name finds in the project | The call is |
|---|---|---|
| has the function | anything | the built-in |
| lacks it | an object, or what may be one | an ordinary call of that name |
| lacks it | surely nothing | unknown, since it fails (208), as [decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md) says |
| isn't known | what could answer the call | unknown: its columns, its rows and what a parameter it is given holds |
| isn't known | anything else, or surely nothing | the built-in, typed |
| lacks it, or isn't known | nothing, in a project with a part that wasn't read | unknown, and it is said where the function may be |

- **Where the name is looked for** is the rule of every other name: a module's own schema and then `dbo`, and in a query file the caller's. So a procedure in `dbo` never finds `sales.string_split`.
- **What could answer** is a table-valued function that takes as many arguments as the call gives, or whose number isn't known; a synonym; and whatever a script renames, drops or makes.
- **What could not** is a table, a view, a scalar function, a procedure, a function of another number of parameters, and the inline function the call is itself in. Below the level the server refuses the module or fails
  the call for each, so a call that gives rows can only be the built-in's.
- **A write's direct target**, as in `DELETE FROM string_split(…)`, is the project's function at every level, and ScriptDom reads it as an ordinary call. Through an alias in `FROM` the call is a read.
- **In another database the source holds**, a module's call is read by that database's level and objects, whatever the level of the one that reads the module.
- **The graph of the objects** reads more than the types do: every definition of an object the scripts give, and their other statements. A call in one is read by the same rule, and a function that only a deployment
  script makes is one the call may run. Where the level is known to be lower and the name finds nothing, the graph says that an object is missing, as for any other call: one made outside the project may run. Where
  the level isn't known it says nothing of such a call, which is taken for the built-in's.
- **`OPENJSON … WITH`** is never the project's: below 130 the server refuses it as it reads the text.
- **A warning that such a call fails**, or that a view over it is refused, is given only where the name surely finds nothing.

**Context.** [Decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md) types such a function where the level isn't known, because below its level the call is an error and never a
result of other columns. That is false where the project has a function of the name: SQL Server runs it. So haruspex gave the built-in's columns to rows of the project's function, and took a parameter
passed to the project's `openjson` to hold JSON.

Observed on SQL Server 2025 (`OwnRowsetFunctionObservationTests`):

| Below the level, the name finds | SQL Server |
|---|---|
| a table-valued function, or a synonym for one | runs it |
| one with another number of parameters, a default included | refuses the module (313, 8144) |
| a table or a view | refuses the module (215) |
| a scalar function or a procedure, though `dbo` has a table-valued function behind it | fails the call (208) |
| nothing | fails the call, or refuses the view or inline function (208) |

`[string_split](…)` means what `string_split(…)` does. `[openjson](…)` is an ordinary name at every level. `dbo.openjson(…)` is refused from 130 (102) and `dbo.[openjson](…)` isn't, so a reason suggests the second.

**Alternatives.**
- *Unknown wherever the level isn't known.* It would lose the claims of every project without such a function, which is nearly every one.
- *Unknown wherever the project has any object of the name.* It would lose true claims, and warn of nothing: no other object can answer the call.
- *Ask in each rule that reads an ordinary call.* About twenty do: what a parameter is used for, what a callee reads, which rows are lost, what is masked, the graph. One that was missed would claim too much. So the call
  is made an ordinary one in the tree, once, before any rule reads it.
- *Change a copy of the tree.* ScriptDom can't copy one. Parsing the text again would lose where each part is in the source.

**Reason.** What runs is known at a known level, so it is read. Where the level isn't known, an unknown is the only claim that holds under both, and the reason says how to settle it: declare the level, or write the function
with its schema.

**What it costs.** A script that renames an object to a name that isn't a literal may make a function of any name, so without a level it makes these calls unknown, as it does every other name without a schema.

**On SQL Server 2022 CU28**, at levels 100 to 160 and with functions in `dbo` called without a schema, the project's function ran below each level above and the built-in from it. 2022 has neither regexp function and no
level 170, so there the project's `regexp_matches` and `regexp_split_to_table` run at every level, as the rule says.

**What is not known.** Another schema, and every other row above, was tried on SQL Server 2025 alone. A CLR function of such a name and a synonym for a function of another database were not. A view keeps the names of the columns it was created with when the level is raised, until it
is refreshed; haruspex reads the source as deployed at the level it gives.

**In the code:** `OwnRowsetFunctions` and `RowsetName`; `ObjectChains`, which counts such a call before it is settled; `OwnRowsetFunctionTests` and `OwnRowsetFunctionObservationTests`. It corrects decisions 0067 and 0231.
