# The SQL Server versions haruspex was observed on

What haruspex says of SQL Server rests on tests that run a real one. This page says which server that is, at which
[compatibility levels](https://learn.microsoft.com/sql/t-sql/statements/alter-database-transact-sql-compatibility-level) the tests
ran, and what they found to differ between the levels. A database at another version, or at a level the tests didn't cover, may
behave otherwise.

## The server the tests run

There is one that every test runs on: SQL Server 2025 CU10, build 17.0.5035.5, on Linux, from Microsoft's container image. The tests pin that image, in
`SqlServerFixture.Image`, and CI runs the differential tests on it, and on SQL Server 2022 as said below. The full-text tests need Microsoft's full-text package, which
that image lacks: they run on the same build with the package added, on a developer's machine and not in CI.

**SQL Server 2022 was observed in part**, on CU28, build 16.0.4335.5. The tests can run there too: each leaves out what 2022 lacks, such as the type `json`, and
`SkippedTests` lists those skipped for it. CI runs the tests on both versions, 2022 from the image pinned in `SqlServerFixture.OlderImage`. Where they found another answer than 2025's, haruspex claims
neither ([decision 0293](decisions/0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md)):

| Construct | 2025 | 2022 | haruspex |
|---|---|---|---|
| `JSON_MODIFY` at an index of an object, `'$.o[0]'` | the document as it was | a key called `$` is written | unknown |
| `DATEADD` with a number past `int`, with `ANSI_WARNINGS` and `ARITHABORT` off | an error (517) | NULL | may be NULL, unless the number always fits an `int` |

Both versions refuse these, 2022 with another error. A message that names the error gives both
([decision 0298](decisions/0298-a-warning-names-the-error-of-each-version.md)):

| Construct | 2025 | 2022 | haruspex |
|---|---|---|---|
| `FOR BROWSE` after the set operation of a cursor's query | 16907 | 198 | names both ([HAR2109](diagnostics/HAR2109.md)) |
| An alias type of `json` | 13657 | 222 | names both (HAR2109) |
| An alias type of `vector` | 42212 | 222, or 102 for `vector(3, float32)` | names both (HAR2109) |
| A key declared `NOT ENFORCED` | 40514 | 102 or 156 | names neither |
| `DATEADD` with a `float` past its range | 8115 | 232 | names neither |
| `last` or a list of indexes in a JSON path | 13660 | 13607 | names neither |

2022 also lacks two things that haruspex lists. No collation there is of version 160. Its `sp_invoke_external_rest_endpoint` has no `@retry_count`, and a call of it
gave 2813, no such procedure.

How each collation folds accents was observed on both versions too
([decision 0226](decisions/0226-accents-are-folded-as-each-collation-folds-them.md)).

**The names SQL Server keeps for its own objects** were also tried once, by hand, on SQL Server 2019, on 2022 and on another build of 2025
([decision 0290](decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md)).

**Nothing else was observed**: nothing else of a version before 2022 or of another build, not SQL Server on Windows, and no Azure SQL.

**A compatibility level isn't a version.** A database at level 150 on SQL Server 2025 is run by the 2025 engine, which keeps some of
the older behaviour and not the rest. The tables here say what the 2025 server does at each level, and nothing of what SQL Server
2019, whose own level is 150, does. Nor is a database's level always its project's: a publish may leave another
([what haruspex assumes](../README.md#what-it-guarantees-and-what-it-cant-see)).

## What ran at which level

SQL Server 2025 takes eight levels, 100 to 170 (`Each_compatibility_level_the_config_file_takes_is_one_the_server_sets_and_no_other_is`).

- **At 170**, the level its databases start at
  (`The_server_is_the_one_the_pinned_image_holds_and_its_databases_start_at_level_170`): every test, whenever it runs.
- **At each of the eight**: the differences in the tables below, each time the tests run
  (`Each_listed_difference_is_what_the_server_gives_at_every_compatibility_level`). Some other tests set the level too, to all
  eight or to a few of them, and each names the ones it sets.
- **At each of the eight, in a query whose hint names level 100 or 170**: the same differences. Only the `CASE` on `IS NOT NULL` follows
  the hint; the others follow the database's level
  (`Only_the_test_of_is_not_null_among_the_listed_differences_follows_a_level_hint`).
- **At 100 to 160**: the tests that observe the server's rules, once, on 12 Dec 2026, to find what differs. CI doesn't repeat
  that run, and some tests were no part of it
  ([decision 0200](decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md)). In the rest, a test that
  meets a statement the level refuses stops there, and says nothing of what it would have checked next. A test written since then
  observes its rule at 170 and at any other level it sets, such as 160 for what the text of a `json` value may hold.

**Full-text search** has no observation below 170. CLR functions and the values the server may compute again were observed at
each level once, in a changed copy of the tests
([decision 0231](decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)).

## What a level lacks

Below some level, SQL Server refuses a construct. The table gives the error it raises there, and *yes* where the construct runs.

The statement gives an error and no result, so a type haruspex gives its result is never wrong, though there is nothing for it to
describe. The last column says what haruspex gives where the database's level is known to lack the construct. Where the level has it, or
isn't known, every row is typed
([decision 0067](decisions/0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).

| Construct | 100 | 110 | 120 | 130 | 140 | 150 | 160 | 170 | Below, in haruspex |
|---|---|---|---|---|---|---|---|---|---|
| `TRY_CONVERT` | 195 | yes | yes | yes | yes | yes | yes | yes | unknown |
| `PERCENTILE_CONT` | 10762 | yes | yes | yes | yes | yes | yes | yes | unknown |
| `PERCENTILE_DISC` | 10762 | yes | yes | yes | yes | yes | yes | yes | unknown |
| `STRING_AGG` with `WITHIN GROUP` | 102 | yes | yes | yes | yes | yes | yes | yes | unknown |
| `STRING_SPLIT` | 208 | 208 | 208 | yes | yes | yes | yes | yes | fails when run |
| `OPENJSON` | 208 | 208 | 208 | yes | yes | yes | yes | yes | fails when run |
| `OPENJSON` with `WITH` | 319 | 319 | 319 | yes | yes | yes | yes | yes | unknown |
| `GENERATE_SERIES` | 208 | 208 | 208 | 208 | 208 | 208 | yes | yes | fails when run |
| The `WINDOW` clause | 102 | 102 | 102 | 102 | 102 | 102 | yes | yes | unknown |
| `TRIM` with `LEADING`, `TRAILING` or `BOTH` | 102 | 102 | 102 | 102 | 102 | 102 | yes | yes | unknown |
| `REGEXP_LIKE` | 195 | 195 | 195 | 195 | 195 | 195 | 195 | yes | unknown |
| `REGEXP_MATCHES` | 208 | 208 | 208 | 208 | 208 | 208 | 208 | yes | fails when run |
| `REGEXP_SPLIT_TO_TABLE` | 208 | 208 | 208 | 208 | 208 | 208 | 208 | yes | fails when run |
| `AI_GENERATE_CHUNKS` | 102 | 102 | 102 | 102 | 102 | 102 | 102 | yes | unknown |

So a statement that uses a construct the database's level is known to refuse has an unknown, whose reason names the level the
construct needs and the error the server raises
([decision 0231](decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md)). A
rowset function the level doesn't find (208) fails the statement when it runs, so a call ends there, and one whose every path
reaches it returns nothing: *fails when run*. A view or inline function over one is refused, and is unknown and warned of. Where the
project has a function of that name, the server runs it instead, and haruspex reads it; where the level isn't known either, the call is unknown
([decision 0294](decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)). One the
server refuses as it creates the module, `REGEXP_LIKE` and a `WINDOW` clause no `OVER` names among them, refuses the whole
procedure, view or function: what reads it is unknown, and it is warned of
([decision 0232](decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md)).

## What answers differently

These run at every level, and give another answer at some. The answer comes back, so a claim that held only at some levels would be
wrong without a sign of it.

| Construct | 100 | 110 | 120 | 130 | 140 | 150 | 160 | 170 |
|---|---|---|---|---|---|---|---|---|
| JSON converted to its own type with a style, inside `FOR JSON` | JSON | JSON | JSON | text | text | text | text | text |
| A `CASE` over JSON that tests `IS NOT NULL` of a column never null, inside `JSON_OBJECT`, with `OPTION (RECOMPILE)` | JSON | JSON | JSON | JSON | JSON | JSON | text | text |
| `SIGN` of a `decimal(38,38)`, with `NUMERIC_ROUNDABORT` on | 8115 | 8115 | 8115 | 1 | 1 | 1 | 1 | 1 |
| `datetime` converted to `datetime2(7)` | .6770000 | .6770000 | .6770000 | .6766667 | .6766667 | .6766667 | .6766667 | .6766667 |

The error is 8115. With `ANSI_WARNINGS` and `ARITHABORT` off as well, `SIGN` gives NULL there instead
(`Sign_of_a_decimal_of_38_places_rounds_it_below_level_130`).

What haruspex claims of each, where the database's level is known and where it isn't
([decision 0201](decisions/0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md)):

| Construct | Known, below the change | Known, from the change | Not known |
|---|---|---|---|
| JSON converted to its own type with a style, inside `FOR JSON` | JSON | text | unknown |
| A `CASE` over JSON that tests `IS NOT NULL` of a column never null, inside `JSON_OBJECT`, with `OPTION (RECOMPILE)` | unknown | text | unknown |
| `SIGN` of a `decimal(38,38)`, with `NUMERIC_ROUNDABORT` on | `decimal(38,37)`, may be NULL | `decimal(38,37)`, never NULL | `decimal(38,37)`, may be NULL |
| `datetime` converted to `datetime2(7)` | `varchar(30)`, never NULL | `varchar(30)`, never NULL | `varchar(30)`, never NULL |

A `.dacpac` or a `.sqlproj` gives the level. For a folder of scripts,
[`compatibilityLevel`](configuration.md#the-databases-compatibility-level-compatibilitylevel) declares it.

## What the tables leave out

They hold what one test observes at all eight levels, not everything that differs. A difference nobody has met is in neither, and nor
are some that other tests observe. Two of those are observed at 160 and 170 only, so nothing is known of them below 160
(`tests/Haruspex.DifferentialTests/FunctionObservationTests.Cryptographic.cs`):

- **Decrypting with another certificate or asymmetric key** than the one that encrypted often gives bytes at 160, and gave NULL at 170
  each time it was tried. So at 160 a value that comes back is no proof that the key was the right one. What haruspex claims is
  the same at every level: the value may be NULL ([`key-unusable`](reasons/key-unusable.md)).
- **The length of what `ENCRYPTBYCERT` returns** is 384 bytes at 160 and 388 at 170, for one key.

If your server breaks a claim haruspex makes, [report it](../SUPPORT.md), with the server's version and the database's level.
