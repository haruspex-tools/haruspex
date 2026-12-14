# A DDL trigger counts where the project has it

**Date:** 14 Dec 2026

**Decision.** The DDL triggers of a project, those `ON DATABASE` and those `ON ALL SERVER`, are read from every kind of source. A
statement that returns nothing itself is gone past unless one of them covers its event and may return a result set:
`ALTER TABLE … CHECK` or `NOCHECK CONSTRAINT` on a permanent table, a permanent table's `CREATE TABLE`, `ALTER FULLTEXT INDEX` and
`DROP LOGIN`. Where one may, the procedure's results are unknown, `trigger-results`.

**A trigger on the server that the project doesn't have is not accounted for.** A server's administrator can add a trigger
`ON ALL SERVER` for any of these events, and what it returns would reach the caller among the procedure's results. Nothing in a
database says whether there is one, and an extract of a database leaves out the server's triggers. So haruspex assumes there is none
that returns results, says so wherever it says what it assumes, and doesn't warn at each statement.

**One the project does have always counts**, for the events it covers, whether or not it returns anything: it runs in `master`, so the
names in it are not the project's, and what it does is not followed. Its body may still weaken a claim, by disabling a constraint of
the project's, as any other body may. So the two rules are one: what haruspex can see counts, and what it can't is assumed not to be there.

**What follows from it.**

- The same database read from scripts with a server trigger and from an extract without it can differ: a `DROP LOGIN` gives unknown
  results in the one and not in the other. Both are true of what each source holds.
- `DROP LOGIN` raises an event of the server's, which a trigger `ON DATABASE` can't name. So it is gone past unless the project has a
  trigger on the server for it.
- A statement on a table named in another database fires that database's triggers, which are not known even when the project has the
  other database's package, since which database a name means is settled where it runs. It stays unknown, with that reason. A write to
  another database's table is warned of and gone past, as before: such writes are common, and these statements aren't.
- A query file passes `ALTER FULLTEXT INDEX` and `DROP LOGIN` alone. The other two may make the project's definitions untrue, by leaving
  a check unenforced or making a table that a name then means. A module is read for that before any walk, and a query file isn't, so what
  follows either statement in one stays unknown.
- A disabled trigger counts, as a disabled DML trigger does, which only claims less.

**Alternatives.**

- *Leave the four statements unknown.* It claims nothing false, but for a trigger few servers have, every procedure that disables a
  constraint round a load has unknown results.
- *Go past them with a warning at each.* A warning says there is something to look at. Here it would be the same for every project
  and every statement, so it would be acknowledged once and read by nobody.
- *Let the config file say the server has no such trigger.* An option whose default is what nearly everyone has asks each of them to
  learn of it. It can be added if someone needs the strict reading.
- *Follow a server trigger's body as if it ran in the project's database.* Its unqualified names would resolve to the wrong objects.

**In the code:** `DdlStatements`, the one list of which event a statement raises; `FiredTriggers`; `Walker.Defines`; `DdlTrigger`.
