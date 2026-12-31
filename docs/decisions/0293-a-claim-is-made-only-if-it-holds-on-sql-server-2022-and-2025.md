# A claim is made only if it holds on SQL Server 2022 and 2025

**Date:** 30 Dec 2026.

**Decision.** Where SQL Server 2022 and 2025 give different answers, haruspex claims only what holds on both: a type both give, a null reason if either
may give NULL, or else an unknown whose reason says that the versions differ. There is no setting for the version.

1. **`JSON_MODIFY` at an index of an object is unknown**, as the last step or one on the way, lax or strict, with `append` or without. Under a lax path, 2025
   leaves the document as it was. 2022 writes a key called `$`: `'$.o[0]'` over `{"o":{"p":1}}` gives `{"o":{"p":1,"$":5}}`. Only that form was seen on
   2022, a number at a lax path's last step, so nothing narrower than unknown is claimed of the others.
2. **`DATEADD` may be NULL unless its number always fits an `int`.** With the caller's `ANSI_WARNINGS` and `ARITHABORT` off, a number past `int` gives NULL on 2022
   and error 517 on 2025, which converts the number to `bigint`. Seen for a `bigint`, a `money`, a `decimal(18,0)` and a literal, each NOT NULL. So a
   `DATEADD` over any of these, or over `COUNT_BIG`, `DATEDIFF_BIG` or `ROW_NUMBER`, now has `arithmetic-overflow`. A declared session with either option on takes it away, as it does any other overflow.
   `DATE_BUCKET` is held to the same test of its width, and so is never NULL for one that always fits an `int`. Those widths were tried on both. That the
   claim holds for every value on 2022 rests on 2022 converting the width to `int` too: there, as on 2025, a `money` past `int` gives an error (237), or NULL with the options off.
3. **A claim that holds on 2025 alone may be made where the project can't be on 2022.** Two things show that: an object that 2022 can't create, for that object and
   what can't exist without it, unless the project defines the name it lacks; and a known compatibility level of 170, which 2022 refuses. No claim uses either yet.
4. **A construct that 2022 lacks stays typed**, as one that a compatibility level lacks does where the level isn't known
   ([decision 0067](0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md)).
   0067's reason is that the statement fails, so no answer comes back to break the claim, unless the project defines the name itself. Where the server doesn't have a rowset
   function such as `GENERATE_SERIES` at the database's level, it runs the project's function of that name, seen on 2022 and 2025. Then haruspex reads the project's function
   at a level known to be lower, and claims nothing of the call where the level isn't known
   ([decision 0294](0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md)). That holds for `REGEXP_MATCHES` and `REGEXP_SPLIT_TO_TABLE` too, which 2022
   lacks at every level it has: they need 170. The same goes for a type's name: what is written `json` is unknown where the project has a type called that
   ([decision 0297](0297-a-project-s-own-type-called-json-leaves-the-name-unknown.md)).

This doesn't say that haruspex supports 2022. [The versions page](../sql-server-versions.md) says what was observed there.

**What it rests on.** The differential tests were run twice on SQL Server 2022 CU28 (build 16.0.4335.5) on 30 Dec 2026, in a changed copy that isn't kept. Many stopped early,
at a construct 2022 lacks, so there may be more differences than they found. The statements in points 1 and 2 are those in
`Under_a_lax_path_json_modify_removes_a_key_for_null_and_changes_nothing_where_its_path_finds_no_place` and
`Dateadd_converts_its_number_to_bigint_which_past_its_range_is_null_under_the_callers_ansi_warnings_off`, which run on 2025 whenever the tests do. The widths that fit are in
`Date_bucket_takes_a_width_that_always_fits_an_int_and_is_null_for_a_wider_one_under_the_callers_ansi_warnings_off`, and the `money` in
`Datetrunc_and_date_bucket_keep_the_dates_type_and_are_null_only_for_a_null_date_or_width`, which passed on 2022.

**Context.** Every rule was observed on SQL Server 2025. Microsoft gives mainstream support to 2022 as well, until 11 Jan 2028. A project may be deployed to either, and the target platform it is built for doesn't
settle which: a database built for 2022 can be deployed to 2025.

**Alternatives.**

- *A setting for the version.* It would earn its place only if the claims given up here were a loss, and in the public corpora and the fixtures none is. A wrong setting would give
  wrong types without a sign of it.
- *Read the version from the project's target platform.* It says what the project was built for, not where it runs, and a folder of scripts has none.
- *Keep the claim where the level is 170.* It would be sound, on the README's assumption that the database has the level its source gives. But it is code that nothing gains from yet.
- *Claim an optional `$` key.* It fits the one form seen, and nothing was seen of the others.

**Reason.** This is [decision 0201](0201-a-level-not-known-gives-no-claim-that-is-wrong-at-a-supported-one.md)'s rule for compatibility levels, applied to versions: an answer that differs comes back, so
a claim that holds on one version alone is wrong on the other without a sign of it.

**In the code:** `JsonPathWrite`, `Typer.DateFunctions.cs`; `FunctionTests.JsonModify.cs`, `FunctionTests.DateFunctions.cs`, `FunctionTests.DateRounding.cs`.

**See also:** [decision 0160](0160-json-a-function-writes-is-typed-where-its-input-s-shape-is-known.md).
