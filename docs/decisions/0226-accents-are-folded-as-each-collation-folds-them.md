# Accents are folded as each collation folds them

**Date:** 17 Dec 2026

**Decision.** Under a collation that ignores accents (`_AI`) of a designator whose ASCII names decision 0220 settles, `NameComparison`
takes a letter for its base (the one letter it decomposes to without its marks: `á` for `a`, `ά` for `α`) where every collation of
that designator and version that ignores accents does so, as observed on the server. Each such letter is replaced by its base before
0220's rules run. Every other letter is compared as before. This amends decision 0220, under which a pair with an accented letter
was never settled.

**Context.** A `WITH` naming `a` and `á` was left unknown under `Latin1_General_100_CI_AI`, though SQL Server refuses it (239), and
a CTE `á` read as `a` was bound only where nothing else could take the name. Observed on SQL Server 2025 RTM-CU11 and 2022 RTM-CU28
(`NameComparisonObservationTests.Accents.cs`):

- Of the 1,452 characters of the Basic Multilingual Plane that decompose to one character and marks, which ones a collation that
  ignores accents takes for their base depends on its designator and version: about 600 under version 80 and 90 collations, about
  1,250 under version 100, and fewer where a language keeps a letter of its own (`á` under Icelandic, `ñ` under Spanish, `å`, `ä`
  and `ö` under the Nordic designators).
- It hardly depends on the other options. The exceptions are a few characters (U+212B, `↚`, `↛`, six Gurmukhi letters under
  version 90) and the Hungarian_Technical designators, whose collations that count case keep `À` apart from `A`
  (`Hungarian_Technical_100_CS_AI`).
- The two versions of SQL Server give the same answer for every collation they share (2,589); SQL Server 2025 adds the `_160`
  designators.
- A collation that heeds accents takes almost no letter with a mark for its base, but some: `Ӛ` (U+04DA) is `Ә` under
  `Latin1_General_CI_AS` and `SQL_Latin1_General_CP1_CI_AS` (239), and two names under `Latin1_General_100_CI_AS`. The model folds
  no letter under one.
- Whether a letter followed by a combining mark is the accented letter depends on the collation and its version, not on whether
  accents count: `a` U+0301 is `á` under `_CI_AS` as under `_CI_AI` (239) and two names under `_BIN2`; `S` U+0326 is `Ș` from
  version 100 and two names with it under version 80. So a combining sequence is settled only against itself.
- A folded letter equals its base beside ASCII characters, a Cyrillic letter, a Han character and another folded letter too,
  wherever it stands in the name.

**What follows from it.**

- The accent table (`NameComparison.Accents.g.cs`) holds, for each designator with its version, the letters every one of its
  collations that ignore accents folds: the intersection over its options. So a few letters stay unsettled under collations that
  do fold them (`À` under `Hungarian_Technical_100_CI_AI`, the characters above), which is sound and costs little.
- The table is written by `The_letters_each_collation_that_ignores_accents_takes_for_their_base_are_the_table_s` from the server's
  answers, with `HARUSPEX_ACCEPT=1`, and that test fails wherever the committed file differs from what the server does. A
  second test checks the letters in context. Bases are stored, not computed, since the command line runs with invariant
  globalisation.
- Behaviour is taken as fixed per collation version, as SQL Server documents it. A collation the catalogue doesn't hold, a version
  not in the table, a designator of 0220's 40, the server's collation and a database whose collation isn't known fold nothing:
  such a pair is unsettled, as before.
- Joining characters (`NameComparison.MayCombineWithAscii`, combining marks among them) are neither folded nor bases, and a name
  with one is still settled only against itself.
- It reaches every comparison of a name the database's collation decides: CTE names, read (`NameEnvironment`) and repeated in one
  `WITH` (`CommonTables.Repeated`); columns and qualifiers through scopes (`Binder.Columns.cs`, `ExposedName`); an object or schema
  in the module's schema or `dbo` (`SchemaNames`, `NameChange`); write targets and writes through an alias or CTE (`DmlTarget`,
  `Binder.Writes.cs`, `Binder.WriteThrough.cs`); a result's repeated columns (`BoundQuery.Listed`); and a star's columns that differ
  only in case (`Binder.cs`).

**Alternatives.**

- *Leave accents unsettled.* Sound, and what 0220 did, but it leaves unknown a `WITH` the server refuses, and every name with an
  accent unsettled against every name it could stand for, which is any.
- *One table per collation.* Exact, at 174 sets rather than 44, to settle a few more letters under a few collations.
- *Fold only to ASCII bases.* A third of the size, but Greek and Cyrillic names with accents would stay unsettled.
- *Fold by .NET's decomposition at run time.* Smaller, but the command line has no Unicode data, and it would still need the
  letters each designator keeps apart, which only the server gives.

**Reason.** The claims rest on what the server binds. A table written from the server's own answers, kept exact by a test that
reads them again, settles the common case (an accented name under `Latin1_General_*_AI`) without a rule that guesses.

**In the code:** `NameComparison.For`, `NameComparison.Compare` and `NameComparison.Unaccented`; `NameComparison.Accents.g.cs`.
