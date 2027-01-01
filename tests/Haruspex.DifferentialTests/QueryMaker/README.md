# The query maker

A random query maker, used as a soundness oracle. It generates a schema, procedures and data from a seed, runs each procedure on a real SQL Server and checks what comes back against the IR haruspex inferred for it, with the
same validator the fixtures are held to ([`IrValidator`](../Validation/IrValidator.cs)). A claim that a value breaks is
shrunk to a small case, written out as one script, ready to become an observation test.

The idea is differential testing with generated programs, as random program generators do for C compilers and SQLancer and
SQLsmith do for database engines; here the oracle is the engine itself, and what is tested is haruspex's claims about it.

## What a batch does

1. **Makes a schema** from the seed ([`SchemaMaker`](SchemaMaker.cs)): two to four tables. A batch whose seed is a multiple of four
   takes the one written by hand instead ([`database/schema.sql`](database/schema.sql)), the only one procedures write to.
   It then **generates** 200 procedures from the seed ([`Generator`](Generator.cs)) and four data sets ([`DataMaker`](DataMaker.cs)):
   every table empty, edge values, few values repeated with a table left empty, and ordinary values.
2. **Infers** each procedure with haruspex, alone, from a folder holding the schema and the procedure ([`Inference`](Inference.cs)).
3. **Deploys** the schema and the procedures into a database of the batch's own, named `hxqm1_` with the seed
   ([`QueryMakerServer`](../Server/QueryMakerServer.cs)), and dropped at the end. A warning that the server refuses to create a
   procedure (HAR2109) is a claim ([`RefusalCheck`](RefusalCheck.cs)): it fails when the server creates the procedure, or refuses it
   first for an error the warning doesn't name, unless the procedure has two faults and the error named is right for one of them
   ([decision 0305](../../../docs/decisions/0305-a-warning-s-number-is-the-error-of-what-it-names.md)). A procedure haruspex types and the server refuses is counted, by error, and doesn't
   fail the run yet: haruspex doesn't warn of every expression the server refuses. Once it does, make that count a finding.
4. **Compares** the SQL type the IR gives each column of a procedure's first result set with the one
   `sys.dm_exec_describe_first_result_set_for_object` describes, as `DescribedTypeTests` does for the fixtures, and counts, by
   reason, the procedures haruspex leaves partly unknown that the server describes: a pointer to where inference could reach
   next, not a failure. The types of the other result sets are held to those the driver reports with the rows
   ([`ReturnedTypes`](ReturnedTypes.cs)).
5. **Runs** every procedure on every data set and validates each call's output, an `OUTPUT` as any other result set. A call
   that raises an error (an overflow, a timeout) is counted and not validated, since the IR describes calls that succeed. A
   procedure that writes runs in a transaction rolled back after it, whatever happened, so every call sees the data set as
   loaded; `qm.reading`'s identity, which a rollback doesn't undo, is put back with `DBCC CHECKIDENT`, only when the call
   moved it, since a reseed gives the value itself next on a table no row has been inserted into since it was emptied, and
   the next value otherwise (observed: a rolled-back insert counts). After each data set's calls the batch checks that the
   next identity is the one a fresh load gives, and fails if not; it counts calls whose rollback found more than one
   transaction open, and each write form's calls and run errors. One broken claim is set aside
   ([`KnownDifferences`](KnownDifferences.cs)), as a limit the Inference README documents: a `FOR JSON … WITHOUT_ARRAY_WRAPPER` result the IR doesn't bound to one
   row is claimed as one object, and over several rows its text is several values, which no parser accepts; and the same
   text in a column, from such a subquery, counted under a cause of its own since the README words the limit for a result. It is set
   aside only where haruspex warns of it, by [HAR2111](../../../docs/diagnostics/HAR2111.md), somewhere in the procedure: several objects without
   a warning are a finding. A set that either of two statements may return is set aside when the text is all it breaks of one of them.
6. **Shrinks** the first few failures ([`Shrinker`](Shrinker.cs)): the body first, then the data, then the schema's tables,
   constraints and columns ([`DatabaseSchema`](DatabaseSchema.cs)), keeping each change while
   the case still breaks the same claim at the same place. A procedure refused for another error than the one named is shrunk while haruspex
   names that error and the server gives another. It is no finding where two forms one step smaller show its two faults: one for which
   both give the error named, and one for which the server still gives its own and haruspex no longer names that error. It is then
   counted among what is set aside. One whose other fault no single step takes out is still reported, such as a `VALUES` list named with a column too many. The finding's message is then the shrunk case's, not the first
   procedure's.

The report counts what was generated, created, inferred and run, the errors by kind, the claims checked by kind and the forms
used, and by reason the columns said to be nullable that never held NULL ([`NullsSeen`](NullsSeen.cs)), which no value judged. It prints each failure as a script between `==== query maker finding` and `==== end of finding` lines. Its digest is a hash of
every procedure and data set, so two runs of a seed can be compared at a glance.

## Why it is built this way

- **Typed by construction.** Every expression is built for a [`Family`](Family.cs) of types that convert into one another
  without an error a value could cause, and only expressions of one family are combined. A value changes family only through
  an explicit `CAST` on a route no value can make fail. So nearly every procedure compiles, and a run error is the data's
  (an overflow), not the generator's. The schema's columns, as the generator knows them, are held to the script by
  `The_schema_the_generator_knows_is_the_one_the_script_creates`. JSON is a family of its own, since the json type can't
  be compared, grouped, ordered or made distinct: it is only read by the JSON functions and `OPENJSON`, nested by
  `FOR JSON` and the constructors, and returned.
- **Schemas that differ.** A claim that rests on a constraint is only tried by the constraints there are. A made schema varies its
  primary keys (one column, two or none), foreign keys, unique constraints and indexes over columns that may be NULL, filtered
  indexes, `CHECK`s, `DEFAULT`s, computed columns and types. Some `CHECK`s and foreign keys are disabled, and their rows break them.
  Each `CHECK` is kept as data too ([`TableRule`](TableRule.cs)), so the rows sit on its edges. A `WHERE` often looks rows up by a key,
  as a claim of at most one row needs.
- **The callers' options, declared.** With nothing declared, an overflow may be NULL, so nearly every sum may be NULL for that
  reason, and a second reason lost beside it shows in no value. Three batches in four declare the options their sessions set
  ([`CallerSession`](CallerSession.cs)), so that a column has only its other reasons, and the database's collation,
  so that a string's length is held to the server's exactly, but for one cut out of a computed column, whose collation haruspex doesn't
  follow ([`ComputedCuts`](ComputedCuts.cs)). The fourth declares nothing, as a project with no config file does;
  a string cut by characters may then be claimed longer than the server makes it, and only that.
- **The columns a condition names are returned.** A condition is what lets haruspex claim more of a column, and a claim too many
  shows only in a value the query returns. So a select list often holds a column its `ON` or `WHERE` names, and families of types
  are chosen mostly from those the query has a column of.
- **Every function, from the reference.** [`Functions`](Functions.cs) lists the built-in functions by the family each gives,
  written by hand from Microsoft's reference and not from haruspex's own catalogue, which could then agree with itself. A test
  holds the list to [what haruspex models](../../../docs/coverage.md): a function modelled is called, or excused with a reason.
  Another has the server take every call.
- **What it generates.** `SELECT` with joins of each kind, joins inside parentheses on the side of an outer join or an `APPLY`,
  `APPLY`, derived tables, CTEs (some recursive), `VALUES`, `PIVOT`, `UNPIVOT`, `CASE`, `IIF`,
  `COALESCE`, `NULLIF`, `IS DISTINCT FROM`, `ANY` and `ALL`, aggregates, `GROUP BY` with `ROLLUP`, `CUBE` and `GROUPING SETS`,
  one inside another or beside a key, over columns and expressions, with `GROUPING` and `GROUPING_ID`,
  `HAVING`, windows with frames, `TOP` with `WITH TIES`, `OFFSET`, set operations of two queries or three, with parentheses or
  without, whose sides may differ in type, subqueries, and the rowset functions
  `STRING_SPLIT`, `GENERATE_SERIES`, `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE`; and JSON:
  `FOR JSON` (`PATH` with nested names, `AUTO`, `ROOT`, `WITHOUT_ARRAY_WRAPPER`, `INCLUDE_NULL_VALUES`) as the result or a
  subquery, `JSON_VALUE`, `JSON_QUERY`, `ISJSON`, `JSON_PATH_EXISTS`, `OPENJSON` with and without `WITH`, the
  constructors and their aggregates, and a `CASE` of JSON or text, over a column of JSON text, a json column and a
  parameter of JSON. And writes with `OUTPUT` ([`Generator.Writes.cs`](Generator.Writes.cs)): `INSERT … VALUES` and
  `INSERT … SELECT`, `UPDATE` and `DELETE` over joins and `APPLY`, through a CTE or a derived table, of one table or a
  join, with `TOP`, and `MERGE` with each action, `$action` and a source of matching or fresh keys. An `APPLY (SELECT TOP (1)
  …)` comes both beside the table written, where it limits nothing written, and as what is written, a parent's children
  applied to it, where its `TOP` limits the rows for each parent row and so not the write; and a CTE holding the `APPLY`
  and a `TOP` derived table with one on its right, whose `TOP` does limit it. What the server refuses (4405, 4406, 271,
  8672, `inserted.*` through a join (404), a `MERGE`'s source in an `OUTPUT` when only `BY SOURCE` runs (4104), and the
  like) is avoided by construction, and keys are made fresh, so nearly every write runs. And control flow, in a fifth of procedures: an `IF` with or without `ELSE`,
  an `IF … RETURN` between two statements, or several result sets, with conditions over the parameters and the tables, so
  which result sets arrive differs between data sets. And calls ([`Generator.Calls.cs`](Generator.Calls.cs)), in a seventh of statements: of one of the
  schema's own procedures, of which each schema has one or two ([`Callee`](Callee.cs)), of `EXEC (N'…')` and of `sp_executesql`; each alone, with
  `WITH RESULT SETS`, or written by `INSERT … EXEC` into a table variable or a temporary table that a query then reads.
- **Values drawn by chance.** A derived table or a `VALUES` list may have a column that is NULL by chance (`CASE WHEN CHECKSUM(NEWID()) % 2 = 0`),
  which the query around it tests: the server may compute the value again after the test ([`Generator.Shapes.cs`](Generator.Shapes.cs)).
  A claim such a value breaks may hold in the next call, so the shrinker calls a candidate that draws one up to ten times, and a kept case is replayed up to forty.
- **Names in another case.** Half the procedures write some columns, tables and parameters in capitals, which the database's collation ignores.
- **What it writes is listed.** [`Written`](Written.cs) lists the kinds of statement, clause and expression, the functions, and the types a column or
  value may have where it stands. Each procedure and its schema are held to the list before a server is sent them. One that holds anything else, or that the
  parser can't read whole, fails the run with its seed; so add a new form to the list with the code that writes it. A smaller procedure the shrinker makes is held to the list too,
  and passed over when it isn't in it.
- **Weighted towards what haruspex models**, with 15% of procedures given one form it doesn't (`GROUP BY ALL`, `FOR XML`,
  `WITH XMLNAMESPACES`, `CHECKSUM_AGG` over a window, `SQL_VARIANT_PROPERTY`, `DATABASE_PRINCIPAL_ID()`, `CHECKSUM_AGG`), so the count of unknowns the server describes
  means something.
- **Some procedures the server refuses.** A sixth hold a statement whose creation is in question
  ([`Generator.Refusals.cs`](Generator.Refusals.cs)): two fifths a form the server refuses, a fifth the nearest one it takes, and two
  fifths two types from any family met by an operator, a conversion, a function or a `UNION`. The generator says only which it wrote.
  Whether a procedure is refused is the server's answer.
- **The checks share no code with inference.** They name only haruspex's IR (`The_checks_name_no_part_of_haruspex_but_its_ir`), so a
  wrong rule can't agree with itself.
- **Reproducible from the seed alone.** .NET's random number generator, seeded, gives the same sequence on every platform and .NET version, each
  procedure has a generator of its own seeded from the batch's seed and its index, and every number is written with the
  invariant culture. Nothing the server does feeds back into what is generated.
- **A generic tree.** A procedure is a tree of text with holes ([`Node`](Node.cs)), each node marked with its role. The
  shrinker knows only the roles: it drops an optional clause or a list item, or puts a child, a NULL or a literal of the
  family in a node's place, or a branch in its `IF`'s. A string that a statement runs is a node too, whose text doubles its quotes as it is
  written, so the shrinker reaches inside it. The procedures a case calls shrink with the schema. Each move makes the text shorter, so the search ends; whether the smaller procedure is still valid
  is the server's to say.
- **Bounded.** Expressions nest at most three deep, queries two, CASE-like expressions four (the server refuses more than ten
  across subqueries), a FROM has at most three sources and a list at most six columns; each call may run ten seconds and a
  batch fifteen minutes, or what is left of the run's time when that is less. Shrinking tries at most 500 candidates for each
  of the first five failures, and stops when that time is over, with the smallest case it had reached.
- **Nothing left behind.** A batch's database is dropped when it ends, and when the run is stopped part-way by SIGTERM or
  its process exits ([`RunDatabases`](../Server/RunDatabases.cs)). SIGINT cancels the run, which then drops
  it too. Only SIGKILL leaves one, named with the run's prefix and the seed; nothing drops it later, so drop it by hand.
- **Explicit.** The batch test is `[Fact(Explicit = true)]`, so the suite never runs it; the generator's own tests
  (`QueryMakerTests`) need no server and run with the rest of the suite.

## Running a batch

A batch runs on the server `HARUSPEX_TEST_SQLSERVER` names, or, when it names none, on a container of its own, removed after it:

```sh
HARUSPEX_QM_SEED=1 HARUSPEX_QM_BATCHES=1 \
dotnet test --project tests/Haruspex.DifferentialTests -c Release \
  --filter-class Haruspex.DifferentialTests.QueryMaker.QueryMakerBatchTests --explicit only --output detailed
```

Batch `n` of a run has the seed `HARUSPEX_QM_SEED + n`. `HARUSPEX_QM_MINUTES` gives the run a time: alone, batches run until it
is over; with `HARUSPEX_QM_BATCHES`, whichever ends first ([`RunLength`](RunLength.cs)). `HARUSPEX_QM_PROCEDURES` makes a smaller batch (200 procedures when
unset), and `HARUSPEX_QM_DUMP` names a folder to write each batch's procedures and data sets to. `HARUSPEX_QM_PREFIX` names
another prefix for the batch's databases (`hx` and up to ten lowercase letters, digits or underscores; `hxqm1_` when unset),
so two people's batches on one server are told apart. `HARUSPEX_QM_KEEP` names a folder to write each batch's report and each finding's
script to. Run a few batches at a time on a server others use.

**A run that tries too little fails**, even when it finds nothing: too few procedures created, typed or validated, or a kind
of claim never checked ([`RunTotals`](RunTotals.cs)). [Decision 0237](../../../docs/decisions/0237-a-query-maker-run-that-tries-too-little-fails.md)
gives the floors, how they were measured, and what the query maker doesn't try.

## Known failures

A wrong claim that isn't fixed yet is kept in [`cases`](cases), one script each, so that a run fails only on a new one
([`KnownCase`](KnownCase.cs)). A finding is printed in that form: to keep it, write its `reason` and what the `server` gives,
once you have run it by hand. Its `session` line says whether the callers' options were declared. Its `status` is `open` while haruspex makes the claim, and `fixed` after.

- **The suite replays every case** (`Every_open_case_still_fails_and_every_fixed_one_passes`). An open case that starts passing
  fails the suite until it is marked `fixed`, and from then on it guards the fix.
- **A finding is a known case only when both its claim and its shape are** ([`CaseShape`](CaseShape.cs)): the shrunk procedure's body
  with its names and literals replaced by marks, and its columns and parameters by their types. A second cause that breaks the same
  claim so stays a finding.
- **A finding that ran out of time may be neither.** One that couldn't be shrunk in time, and breaks the claim an open case breaks, is
  reported as not judged: it is printed and kept, and doesn't fail the run. Run its seed again with more time to see which it is.
- **They aren't folders of `tests/fixtures`**, whose snapshots are claims accepted as true. A snapshot of a wrong claim would
  record it as right.

## Reading a finding

A finding is a claim a call broke, a type the IR gives that the server describes differently, or an exception haruspex threw. Its script starts with
`SET QUOTED_IDENTIFIER ON`, which the schema's persisted computed column needs and plain `sqlcmd` leaves off. It is a bug in haruspex only
once the shrunk script, run by hand on the server, shows the server doing what the IR says it can't: a finding may be the
generator's fault instead (a form the validator misreads, say). Each real one becomes a case, then an observation test and a fix of its own.
