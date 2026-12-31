# A warning names the error of each version where 2022 and 2025 differ

**Date:** 31 Dec 2026.

**Decision.** Where SQL Server 2022 and 2025 both refuse something and give it different numbers, a message that names the error gives both and says which version gives which:
`(error 198 on SQL Server 2022, 16907 on 2025)`. A number given alone is right on both, but for what the first point under the table leaves out. These are the ones haruspex names:

| Construct | 2022 | 2025 | Said by |
|---|---|---|---|
| `FOR BROWSE` after the set operation of a cursor's query, in parentheses or not | 198 | 16907 | [HAR2109](../diagnostics/HAR2109.md) |
| An alias type of `json` | 222 | 13657 | HAR2109, and the reason a table type with a column of one is unknown |
| An alias type of `vector`, of 1 to 1998 dimensions | 222, or 102 with its base type written, `vector(3, float32)` | 42212 | the same |

- **What uses something that 2022 lacks is out of this.** 2022 refuses it for that, such as the type `json` (2715), whatever else is wrong with it. The warning names the other fault, by 2025's number: `'json'` as the type of an xml `value()`
  whose path may find several nodes gives 2389 on 2025, and 9500 on 2022. An alias of `json` is in the table because its type is the fault on both.
- **2022's number for `vector` is given as `102 or 222`**, since `vector(3)` and `vector(3, float32)` are one type to haruspex.
- **Where one version refuses and the other doesn't**, two numbers wouldn't do. That is a claim that holds on one version alone, which
  [decision 0293](0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md) rules out.

**Context.** The warnings said 16907, 13657 and 42212 alone. They were right that the object can't be created, and gave a reader on 2022 a number that isn't the one the server shows.

**What it rests on.** Seen on SQL Server 2025 and on 2022 CU28 (build 16.0.4335.5), on 31 Dec 2026, by the same tests:
`An_unread_cte_or_for_browse_is_refused_in_every_kind_that_holds_the_statement`, and `An_alias_of_vector_is_refused_with_the_error_of_each_version` beside the rest of `RefusedTypeObservationTests` for the types. The rest of the tests that compare a warning with the server's error
ran on 2022 too, and found no other. [The versions page](../sql-server-versions.md) lists the differences that no message names.

**Alternatives.**

- *`198 or 16907`.* Shorter, but a warning says that of two numbers either of which one server may give, as in `402 or 8117`.
- *Only the number of the version the project is built for.* A database built for 2022 can be deployed to 2025, so the target platform doesn't say (decision 0293).
- *No number.* The number is what a reader searches for.

**In the code:** `ModuleRefusal.ByVersion`; `BrowseClause`, `RefusedType`, `TableTypes`.
