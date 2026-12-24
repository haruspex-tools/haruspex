# Advice is given for the place as well as the reason

**Date:** 24 Dec 2026

**Decision.** What haruspex says to do about a value that is unknown or may be null comes from one file, `IrWaysOut`, which is given the
value's reason and its place. Each way out is either a change to the SQL, in words, or an entry in the config file, with the place it is
written (`procedures["lib.p"].paths["[].title"]`). The generated comments, `haruspex explain`, the warnings and `haruspex check` all
take their advice from it.

- **The reason decides the change to the SQL.** A misspelt column is corrected, an object defined twice is defined once. Where only the
  data or code outside the project knows the answer, there is no such change and the entry stands alone.
- **The place decides the entry**, by the rules the entries are applied by:

| The value is in | An unknown type | A null the data rules out |
|---|---|---|
| a procedure's results | `"type"` and `"import"` at its path | `"nullable": false` at its path |
| one of several types | `"type"` and `"import"` at the path of the whole value | none |
| a recursive function's type | `"type"` and `"import"` at the path of a value that holds it | none |
| a query file, or a procedure whose results are declared | none | none |

- **What a procedure returns** is declared under `"results"`, but not where its result sets depend on the path taken (`varying-results`) or
  the database refuses its SQL (`refused`,
  [decision 0247](0247-a-refusal-is-an-unknown-reason-of-its-own.md)). A declaration lists the result sets a call returns. Where that differs
  from call to call no list is true, and the generated function would drop a set without a word.
- **The comment doesn't give the entry's place**, to stay short. `haruspex explain`, whose command the comment ends with, does.

**Context.** Advice was given for the reason alone. Every unknown field was told to declare the procedure's results, which haruspex
refuses where the results are known and one field in them isn't. A null inside a value of several types, in a recursive function's type or
in a query file was told to declare `"nullable": false`, which is refused in each.

**Held by** `AdviceTests`: for each reason and each kind of place it reads the advice a run prints, follows it and runs again, and for
every fixture it applies each entry `IrWaysOut` gives. A reason added without a case fails.

**Alternatives.**

- **Better words for each reason.** The words can't be true of every place, since the same reason is met in each.
- **Making each entry work everywhere.** A path into one of several types would have to say which, and one into a shared type would change it
  for procedures the entry doesn't name. Both are worth having, and neither is needed for the advice to be true.
