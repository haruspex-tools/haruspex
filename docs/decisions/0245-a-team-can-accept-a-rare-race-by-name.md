# A team can accept a rare race by name

**Date:** 26 Dec 2026

**Decision.** The config file's `assume` names a race that the team accepts, and haruspex then claims what is true whenever the race doesn't happen. Each is off unless the file says `true`, whatever the project. There is no switch for all of them. The names:

- **`scansFindEachKeyOnce`**: a scan meets each key once, whatever another session does while it runs. It gives back the claims that [decision 0242](0242-a-scan-can-repeat-or-miss-a-row.md) gives up.
- **`checksHoldUnderNolock`**: a row read uncommitted keeps the facts a `CHECK` proves, which [decision 0251](0251-a-row-no-constraint-judged-keeps-its-columns-types.md) gives up. **It is decided and not built.** The config file refuses it, and says that this version
  can't assume it, so that nobody sets it and believes that it works. No result in the public corpora or the fixtures lost a claim to that rule, so it waits until someone needs it.

The IR lists the names assumed in `source.assumptions`, sorted, left out when there are none, and each generated file's header says what each means. `check` fails when they change, though no claim does. Against a baseline read under another list it gives the warning HAR6027, since a
result may then fit only by what is assumed. No single claim says that it rests on one, as none says that it rests on `session`.

**Context.** Decision 0242 made a lookup by a whole key "any number of rows" wherever SQL Server may scan for it. That is true, and for a team that can't change the SQL it costs a useful type to exclude something that they may never meet. They can say what they accept, and a reader of the output then sees it.

**Which races qualify.** SQL Server gives the wrong result only when another session acts in a short moment, and the same query run again gives the right one. A claim that is wrong each time the data is a certain way never qualifies. How rare a race is on a busy server isn't known: the tests
hold a writer still to make it happen. So the documentation gives no frequency.

**What stays strict under `scansFindEachKeyOnce`:**

- **A key read with `NOLOCK` or at `READ UNCOMMITTED`**, and no setting changes that. A page split may show such a read a row twice. Microsoft documents it and the tests never observed it, so nothing here can say that it is rare, and a busy table splits pages all day. A row that moves during the read
  can do the same there, so a promise about scans at `READ COMMITTED` couldn't cover it.
- **A key of a row that may be history** (`FOR SYSTEM_TIME`). It can be wrong each time that row is read, so it isn't a race.
- **Anything that may read either**: a view, a function, a CTE or a derived table with one of them at any depth, a table with a computed column that calls such a function, and a call of a scalar function whose body has one. The rule isn't refined: one such read anywhere in it leaves the whole of it strict, even
  where the key looked up is another table's.
- **What haruspex can't read**, which may have a `NOLOCK` inside: an object the project doesn't have, a system view, a rowset it doesn't know.
- **A table with a security policy, and anything that reads it.** The server adds the policy's predicate to every read of the table, and haruspex doesn't follow which function that is, so what it reads isn't known.
- **A view or a table-valued function of another database, and a table of one that has a computed column.** A synonym there for one of these is the same. What they read isn't followed.
- **A scalar function called with a database's name**, `far.dbo.f(p.code)`, and anything that calls one. Which database that is isn't known, so neither is what the function reads.
- `PIVOT`, `UNPIVOT`, a full-text function, and a global temporary table read with an index hint.

Everything else that decision 0242 gives up comes back, the shapes that were never seen to go wrong among them, and with it "exactly one row" after a guard that holds the row, and a value that is then never null.

`UncommittedReaders` decides which objects are clean. It lists what is known to be clean and takes everything else for unclean, so that a form it doesn't know costs a claim and never makes one.

**Alternatives.**

- *One switch for loose claims.* A team couldn't say what it accepts, and a rule added later would loosen its types without a word.
- *A setting for each procedure.* More careful, but one query can be put right in the SQL, by `TOP (1)` or by taking the `NOLOCK` out, which removes the risk and not only the warning of it. It can be added later.
- *In `session`.* That block states facts about the callers, which someone can check. These can't be checked: a team decides to live with them.
- *Drop the strict rule where the project says that `READ_COMMITTED_SNAPSHOT` is on.* It helps only a read that takes no locks (decision 0242).
- *A warning in place of a setting.* The claim would be wrong for everyone who doesn't read the warning.
- *Leave out `source.assumptions` and say it in the header alone.* A program that reads the IR would take a claim for a guarantee.
- *A new version of the IR.* No release has carried 0.49, and a document is labelled by what it holds, so the property is added within it ([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)). A document that assumes nothing is what it was.

**In the code:** `Assumptions`, `Cardinality.RowsMayMove`, `Cardinality.IsAssumedToStay`, `UncommittedReaders`, `IrSource.Assumptions`, `IrSourceText`, `IrFit`; `AssumedScansTests`, `AssumedTests`, `tests/fixtures/ferry`.
