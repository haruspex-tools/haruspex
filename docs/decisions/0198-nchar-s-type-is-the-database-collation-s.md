# NCHAR's type is the database collation's

**Date:** 11 Dec 2026

**Decision.** `NCHAR(n)` is typed by the database's default collation, the first result type in haruspex that depends on it:
`nvarchar(2)` under a collation that reads supplementary characters, `nchar(1)` under any other. Where the collation isn't
known, the call is unknown, `unsupported-expression`, and its reason names the config file's `collation` setting, which gives it.

- **Which collations.** `_SC`, `_SC_UTF8`, and a version-140 collation that is not binary read supplementary characters; `_UTF8`
  alone, a `_BIN2` of version 100 and 140's `_BIN` and `_BIN2` don't. That is the test that decides whether `LEN` counts a surrogate
  pair as one character, which CheckReader reads a CHECK's minimum length by, and both call it:
  `CollationCatalogue.ReadsSupplementaryCharacters`. A unit test holds it over every collation the catalogue has
  (`Nchar_and_len_read_supplementary_characters_under_the_same_collations`), so the two can't drift.
- **The database's collation alone.** A `COLLATE` on the result changes its collation, never its type nor its value. A column's
  collation doesn't come into it, since `NCHAR` reads none.
- **Nullability**, under both: NULL for a code below 0 and for one past the last the collation reads, 65,535 or 1,114,111, which a
  `tinyint` and a literal in range can't be; a `bigint` converted to `int` may overflow, as `CHAR`'s may. A surrogate code alone,
  such as 55,296 or 56,320, gives that one UTF-16 code unit.

**What it rests on.** Observed against SQL Server 2025 at levels 160 and 170 in a database of each of seven collations
(`Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range`), and the conversion of
its code (`Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut`), in
`FunctionObservationTests.Nchar.cs`.

**Context.** `NCHAR` is the most used of the functions FN4 types: 158 calls in the public corpora, most in tools for database
administrators. A database's source records its collation only as a package or a project does; a folder of scripts doesn't, and
then the config file's `collation` says it, or nothing does. The coordinator approved the rule on 11 Dec 2026.

**Alternatives.**
- *`nvarchar(2)` where the collation isn't known*, since its values cover `nchar(1)`'s. The IR names the SQL type, and a client
  binds and declares by it, so this is a wrong claim about the type, which haruspex never makes to cover a gap.
- *`nchar(1)` everywhere*, as the describe of a database of the server's default gives. Under an `_SC` collation that type can't
  hold the surrogate pair the call gives for a code past 65,535.
- *A test of its own for `NCHAR`.* Two copies of one rule about collations would drift, and the next function to need it would
  make a third.
