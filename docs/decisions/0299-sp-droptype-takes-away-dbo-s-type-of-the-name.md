# `sp_droptype` takes away `dbo`'s type of the name

**Date:** 31 Dec 2026.

**Decision.** A call of `sp_droptype` counts as a `DROP TYPE` of `dbo`'s type does, wherever a statement that drops a type is read: in a script, in a body and in a string that either runs.

- **The type is `dbo`'s**, whoever makes the call, and the name is taken whole. `'dbo.code'` and `'[code]'` name no type called `code`.
- **What is of the type then follows the rule for any dropped name.** Where a statement may make the name again, by `sp_addtype` or a `CREATE TYPE` in a string, a column of the type is unknown, as after `DROP TYPE`. Where none does,
  the type stays as it is defined. A source that defines the type twice is refused as before ([HAR1002](../diagnostics/HAR1002.md)).
- **A name that isn't a literal** may be any type's in a script, and isn't followed in a body, as with `sp_rename`.

**Context.** A script may define `dbo.code` as `varchar(10)`, drop it with `sp_droptype` and make it again with `sp_addtype 'code', 'int'`. A column of a table created after that is an `int`, and it was typed as text.

**What it rests on.** Seen on SQL Server 2025 (`Sp_droptype_drops_dbos_type_of_the_whole_name_that_nothing_uses`), and by hand on 2022 CU28 (build 16.0.4335.5) on 31 Dec 2026, with the same results:

- A caller whose default schema has a type of the name too loses `dbo`'s. A type that is only in another schema isn't found (15036).
- The call is refused where a column or a parameter uses the type (3732), and the type stays. A use inside a body doesn't stop it. A table type is dropped as an alias type is.
- With no type made after it, what names the type is refused (2715).

So with no new type every answer that comes back is of the old one, whether the drop worked or not.

**Alternatives.**

- *Take the last type that a script makes.* The order of statements is known within one script, but a drop may be refused, and scripts and bodies run in an order the source doesn't say.
- *Say that a table of a dropped type fails.* It is true only where the drop worked, which rests on what else the database holds.

**Reason.** The old type is a wrong claim where another is made of its name, and a drop alone leaves nothing else that could answer.

**In the code:** `NameChanges.TypeCall`, `ScriptCreations`; `NameChangeTests`, `ScriptCreationsTests`.
