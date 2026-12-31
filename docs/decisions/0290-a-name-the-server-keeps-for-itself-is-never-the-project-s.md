# A name the server keeps for itself is never the project's

**Date:** 30 Dec 2026

**Decision.** Where a name read, written, called or run is one that SQL Server keeps for an object of its own, haruspex claims nothing of the project's object
of that name. A project's procedure that no call can run, such as `dbo.sp_who`, is left out of the output. Each object whose name does this has a warning,
[HAR1029](../diagnostics/HAR1029.md).

**Context.** A project may define `dbo.sysfiles` or `dbo.sp_who`, and SQL Server creates both. `SELECT … FROM dbo.sysfiles` then reads the server's own view, with
other columns, and `EXEC dbo.sp_who` runs the server's own procedure. For the first, haruspex gave the types of the project's table. For the second, it wrote a function
that sent the project's parameters to the server's procedure.

**What SQL Server 2025 does.** "Server" means that the server's object is used, or that the statement is refused because that object doesn't fit it. "Project" means that
the database's object is used.

| The name | `dbo.name` | `name` | `shop.name` |
|---|---|---|---|
| One of 38 compatibility views, such as `sysfiles` and `sysobjects` | server | server | project |
| A procedure of `sys` named `sp_…` | server | server | project |
| A procedure of `sys` named `xp_…` | project | server | project |
| A function of `sys` named `fn_…` | project | server | project |
| Any other name of an object of `sys` | project | project | project |

- It holds for reads, writes, calls and `EXEC`, through a synonym, where the name is written with its database's, and at each of the compatibility levels 100, 130, 150 and 170.
- A synonym that has one of the 38 names is itself never read.
- **On SQL Server 2019 and 2022,** the same 38 names mean the server's views in `dbo`. One example of each other row that names the server's gave the same there as on 2025: `sp_who`, `xp_msver`, `fn_helpcollations` and a table
  named `sp_who2`. This was tried once on each version, by hand, at its own compatibility level.
- The database's collation says whether case counts: `dbo.SP_WHO` is the project's where it does. An accent always counts, even where the collation ignores it. A trailing blank counts in the name of one of the 38 views, so `dbo.[sysfiles ]` is the project's, and not in a procedure's.
- `TRUNCATE`, `ALTER`, `DROP`, an index, a foreign key and a trigger mean the project's object, whatever its name.

**What follows.**

- **A read, a write or a call as a function** by such a name is unknown, with the reason [`unresolved-table`](../reasons/unresolved-table.md) in `FROM`. The four `fn_` functions that
  haruspex knows, such as `fn_my_permissions`, keep the types of the server's own.
- **`EXEC` in another schema than `dbo` and `sys`** runs the project's procedure, and is followed, whatever the name. So is `EXEC dbo.xp_…` where the project has the procedure.
- **`EXEC` of a name the server keeps** is unknown, unless it surely is a procedure that haruspex [knows](../../src/Haruspex.SqlServer.Inference/README.md#what-stays-unknown). Any other
  `sp_` or `xp_` name in `dbo`, or without a schema, stays unknown too, since the server may have a procedure that the list lacks.
- **The graph of what uses what** has no edge to the project's object where a statement reads or writes one of the 38 names in `dbo`, itself or through a synonym: the edge is to the server's view, under `sys` (`sys.sysobjects`). For any other name the server keeps, the edge stays, marked as possible: a server that lacks the name uses
  the project's, and a missing edge can't be seen. The edge of a statement that changes or drops an object stays as it was.
- **A procedure in `dbo` with one of the 38 names, or an `sp_` name on the list,** has no schemas and no function. A config file may still name it: that is no error.

**Where it isn't sure that the names match**, such as `dbo.SP_WHO` in a folder of scripts whose config file gives no collation, or a name that differs in an accent, a claim is taken away and nothing is left out. The procedure's
results are unknown, and so is the type of each parameter, as for [a changed procedure](0261-a-changed-procedure-s-parameters-have-no-type.md). To leave it out would take a function that may work, for a
doubt that the config file can end: `"collation"` alone does for a database that ignores case, and one where case counts needs `"catalogCollation"` too. What stays is each parameter's name, whether it has a default and whether it is `OUTPUT`: where the server's procedure differs in one of
these, the call fails and the error says so. Results and JSON that a person declares stay too, as their claim.

**The list of names** is a file in the repository, `ServerNames.txt`: the names of SQL Server 2025's `sys` procedures and `fn_` functions, read from two builds of it, with those of SQL Server 2019 and 2022, those of Microsoft's `master.dacpac`
packages 160.2.8, 170.0.0 and 170.0.4, and the 38 views.

- **It can't be shown to be complete.** Versions differ: 18 procedures and one function of 2019 or 2022 aren't in 2025. Builds differ too: two builds of 2025 do in six procedures. A later version, another build or Azure SQL may have a name that the list lacks, and a project's `dbo` procedure of
  that name is typed as any other. An observation test fails where the test server has a name that the list lacks.
- **It costs an output where the server lacks a listed name.** On a version or build without that procedure, the project's own runs, and haruspex still leaves it out. To get
  the function back, rename the procedure or move it to another schema. A name too many costs a function, which a warning reports. A name too few gives types of another procedure, which nothing reports.

**What isn't observed:** a CLR procedure or function with one of these names, Azure SQL, and names newer than the list. The rule is applied to the first two all the same.

**Alternatives.**

- *Go by the beginning of the name alone.* It needs no list, but many projects name ordinary procedures `sp_…`, and each in `dbo` would lose its function.
- *Keep the function, with unknown parameters and results.* It would call another procedure than the one it is named for.
- *An error.* The project deploys, and everything else in it can be typed.
- *Follow `EXEC dbo.sp_get_orders`, a name the list lacks.* It would rest a caller's types on the list being complete. It stays unknown.

**In the code:** `ServerNames` holds the list and the rule, `Binder` asks it for each name, `WrittenNamesFinder` for the graph, `ProcedureCalls.NotWhatRuns` takes a procedure's own claims away and `IrInference` leaves it out. `ServerNameObservationTests`
observes the table on SQL Server 2025, and no test repeats what was tried on 2019 and 2022.
