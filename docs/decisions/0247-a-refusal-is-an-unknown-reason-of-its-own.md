# A refusal is an unknown reason of its own

**Date:** 23 Dec 2026

**Decision.** A value or a result that is unknown because SQL Server refuses the SQL it comes from, or may, has the unknown reason
`refused` (`IrUnknownReason.Refused`), with the note [HAR2027](../diagnostics/HAR2027.md). It is unknown because "the database refuses
the SQL it comes from, or may, when that is created or when it runs", and its way out is to "change the SQL, or the declared
compatibility level, as the unknown's detail says".

- **One reason for three cases.** The same place in the code finds an object the server surely refuses to create; one it refuses
  to create, or creates and then fails to run, because a name in it may not exist yet; and one that is refused only if the
  database's collation takes two names for one. The text says "or may", so that it is true of all three, and the unknown's detail says
  which it is, the server's error and what to change.
- **It never asks for a declaration.** `haruspex explain`, the comments in the generated module and `haruspex check`
  ([HAR6016](../diagnostics/HAR6016.md)) all take their advice from the reason, so none of them tells a reader to declare the results
  of a procedure that can't be created.
- **A declaration still applies.** A procedure whose results are declared under `procedures["…"].results` keeps them, and gets its
  function, even where the server surely refuses the procedure. [HAR2109](../diagnostics/HAR2109.md) then adds that each call fails.
- **What isn't a refusal keeps its reason.** `unsupported-query` and its kin say that haruspex doesn't model a form, which a declaration
  can answer. A column without a name in `FOR JSON` stays `unnamed-column`, whose way out, to name it, says more.
- **It joins IR 0.49**, as no release has carried that version
  ([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)). A document that holds the reason is labelled
  0.49, and the reader and the schema refuse it under an older label.

**Context.** A refusal was `unsupported-query`, "a query form is not modelled yet". The detail beside it named the server's error and
what to change, but the summary, the generated comments and `check` advised the reader to declare the results. Doing so gives a
function whose every call fails.

**Alternatives.**

- **A reason for each case, sure and unsure.** The detail already tells them apart, and what the reader does is the same: change the SQL.
- **Refusing a declaration on a procedure that is surely refused.** The warning can be untrue, in the cases [HAR2109](../diagnostics/HAR2109.md)
  lists, and a declaration is then the only way to get a typed function.
- **Better details under the old reason.** A tool that reads the IR has the reason to go by, not the detail.
