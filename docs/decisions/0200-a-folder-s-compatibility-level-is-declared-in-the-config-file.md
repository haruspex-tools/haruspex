# A folder's compatibility level is declared in the config file

**Date:** 12 Dec 2026

**Decision.** The config file's `compatibilityLevel` says the database's compatibility level where its source doesn't, as
`collation` says its collation. It is one of the levels SQL Server 2025 supports, as a number: 100, 110, 120, 130, 140, 150, 160
or 170. Any other value is an error at the setting ([HAR3005](../diagnostics/HAR3005.md)).

1. A level the source gives wins: a DACPAC's, or a `.sqlproj`'s `CompatibilityMode` or `DSP`, even where another setting of the
   project can't be read. A declared level that disagrees is a warning ([HAR6050](../diagnostics/HAR6050.md)), and one that agrees
   is said nowhere. Where the project's own level is what can't be read, it isn't known, which reading the project says
   ([HAR1008](../diagnostics/HAR1008.md)), and the declared level is used.
2. It works both ways. A level declared settles what no level leaves unknown, and it takes away what that level lacks:
   `STRING_SPLIT` is unknown in a folder declared at 120, as in a project at 120
   ([decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).
3. With none declared, a source that gives none gets only what holds at every level
   ([decision 0201](0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md)), and each reason that rests on the
   level names the setting. Where the level is known, a reason that names it says what gave it: the setting, or the
   project.
4. The IR records the level only where the declared one was used, as `source.compatibilityLevel`, and on the baseline's source
   too. `check` reports it changing, and each generated file's header says it. The property is in IR 0.49, and only a document that
   holds it is labelled so on its account ([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)).
5. An `ALTER DATABASE` in a script isn't read for a level, and `haruspex init` writes no line for the setting.

**What it rests on.** `ALTER DATABASE` sets each of the eight levels and refuses any other with error 15048
(`Each_compatibility_level_the_config_file_takes_is_one_the_server_sets_and_no_other_is`). What differs by level is in decisions
0067 and 0201. The tests that observe the server's rules were run again in databases at each level from 100 to 160, to find what
else differs.

**What wasn't observed.** Three groups of tests were missing from those runs, so what they observed was known at 170, the
server's default, and at no other level but as said here. Corrected on 13 Dec 2026: this named only the first. Corrected on
18 Dec 2026: the first two have since been observed at every level.
- **CLR functions** were observed below 170 only at 130, where the claims made of them held. They have since been observed at
  each level from 100 to 160, and no claim is wrong at any
  ([decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)).
- **Values the server may compute again** ([decision 0150](0150-a-value-the-server-may-compute-again-is-proved-by-no-filter.md))
  were observed below 170 only at 130, by a copy of the tests that makes its rows without `GENERATE_SERIES`, which 130 lacks. Two
  of them expect a NULL that 130 doesn't return, where haruspex claims only that the value may be NULL. They have since been
  observed at each level from 100 to 160 the same way: the same two expect a NULL that no level below 150 returns, and no claim
  is wrong at any
  ([decision 0231](0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)).
- **Full-text search** has no observation on record below 170.

Nothing haruspex claims of these is known to rest on the level, and no test shows that it doesn't. In the other tests, one that
meets a statement the level refuses stops there, and says nothing of what it would have checked next.

**Context.** What some functions and expressions give depends on the level, and a folder of scripts records none, so a folder's
owner could say it only by writing a project file around the scripts.

**Alternatives.**
- *Let the setting win over a project's or a package's level.* The database deployed from the project has the project's level, so a
  stale setting would give types that are wrong, and a warning would be all that said so.
  Corrected on 23 Dec 2026: the database doesn't always have the project's level, as the amendment below says.
- *Take any whole number.* A level the server doesn't support is a slip, such as 16 for 160, and every comparison with it would
  still give an answer.
- *Record the level the source gives too.* It is read from the source and is nobody's assumption, so recording it would change
  every project's and package's document to say what its source already does.
- *Read `ALTER DATABASE` in the scripts.* Such a script may be for another database, or run only at creation, and the level
  in effect is the database's own, which may have been changed since.
- *Have `init` write the line, commented out.* Most new folders don't need it, and the reasons name it where one does.

**Reason.** The level is a fact about the database that only its owner knows, so it is a declaration, recorded where the claims
that rest on it are read, as a declared session and a declared build are
([decision 0122](0122-the-ir-records-the-packages-declared-builds.md)).

**Amended** (23 Dec 2026). A project's level still wins over the setting, but not because the database has it. Observed with DacFx
170.5.96: a publish with SqlPackage's defaults leaves the level and the collation of a database that exists, and a new database has the
project's collation and the server's level. With
`/p:ScriptDatabaseCompatibility=True` and `/p:ScriptDatabaseCollation=True`, the one that exists takes
both. The project's level wins because it is the one its SQL is written for and built against, and the two can be
made to agree. That the database has it is an assumption, and [the README](../../README.md#what-it-guarantees-and-what-it-cant-see)
lists it with the query that checks it.

**See also:** [Configuration](../configuration.md#the-databases-compatibility-level-compatibilitylevel).
