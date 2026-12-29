# Names are compared as the collation compares them

**Date:** 15 Dec 2026

**Amended by** [decision 0226](0226-accents-are-folded-as-each-collation-folds-them.md): under a collation that ignores accents,
a letter is taken for its base where every such collation of its designator does so; and by
[decision 0248](0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md): what this record calls the database's collation
is its catalog's, which may be another.

**Decision.** A name is taken for another only as SQL Server's collation for it compares them, and the comparison has three
answers: the same, different, or not settled (`NameMatch`). The database's collation decides columns, aliases, CTEs, derived
columns, schemas and objects; the server's decides variables, temporary tables and table variables, and their columns. Where a
reference has a settled match in the nearest scope it binds to it; where it has only matches that are not settled, it binds to
the one only if nothing further out may match, and otherwise it is unknown, with a reason that names the collation. Where the
collation is not known (a folder of scripts that names none, and always the server's), haruspex assumes it settles ASCII names
one way or the other, and says so.

**Context.** Names were matched ignoring case everywhere, with trailing spaces counted except in `PIVOT`. On the test server that is
SQL Server's rule only for a case-insensitive collation and names without trailing spaces (observed:
`NameComparisonObservationTests.cs`):

- Under `Latin1_General_100_CS_AS` and `Latin1_General_100_BIN2`, a column read in another case than its name is refused (207),
  and an outer scope's column of that case is read instead of an inner one in another case.
- Only U+0020 at a name's end counts for nothing, under every collation, binary ones included. A leading space, a tab and U+00A0
  count.
- Linguistic rules take names apart, or together, by more than case: `straße` is `strasse` under `CI_AS` and `CS_AS`, `é` is `e`
  under `CI_AI`, and a full-width letter is its ASCII one. Of the 732 collations the server lists, 41 designators compare some ASCII
  names by more than case (contractions such as Hungarian `cs`, Turkish and Azeri `i` and `I`, `v` and `w` in Finnish_Swedish,
  `F` and `g` in Welsh, and a `:` in Mohawk, which counts for nothing beside a letter); a binary collation always compares the
  names' code points.
- Built-in functions, catalogue views' columns, and the names `inserted` and `deleted` are found ignoring case under every
  collation.

**What follows from it.**

- `NameComparison.For` gives the rule from the collation's name: binary, ignoring case, by case, by more than case for the 41
  designators, or not modelled for a name the catalogue doesn't hold. Under a rule not modelled, only names the same after the
  trailing spaces are settled, and any other pair is not.
- Under the 41 designators, names the same after the trailing spaces are one, and a pair that may be one is not settled. Any other
  pair is different, so `item` and `order` are two names under Danish. What each designator takes for one beside case is little
  (observed over every string of up to four letters: `No_collation_takes_two_ascii_names_for_one_that_NameComparison_tells_apart`):
  `v` and `w` in Finnish_Swedish and Estonian, `i` and `y` in Frisian, `f` and `g` in Welsh, a letter such as `cs` written
  twice, or doubled by its first character alone, in Hungarian, and a `-` in Maori and a `:` in Mohawk, which count for nothing beside
  a letter. `NameComparison.Alike` lists them.
- Under the assumption, every pair of ASCII names that differ only in case is one name or two, all alike. So a column the
  nearest scope has in another case is read where a scope further out has the name only in another case too: either the
  collation ignores case and the nearest is read, or it counts case and the statement is refused (207). This holds of columns
  that one collation compares, not of a temporary table's beside a table's, whose collations need not agree.
- A pair with a character outside ASCII is not settled where the collation's linguistic rules may equate it with the other name;
  where they can't, the pair is different. A character that some collation outside the 41 designators takes for ASCII characters
  or for nothing (observed over the Basic Multilingual Plane, `NameComparison.MayStandForAscii`: `ß`, `æ`, accented letters,
  ligatures, a soft hyphen, and every character added to Unicode after a version 80 collation) stands for any run of characters;
  every other one stands for one or more characters outside ASCII and never for ASCII ones. So `нет` is never `id`, and a column
  written in another script than any of its table's is reported missing. A character that some such collation joins with an ASCII
  character before or after it into one letter, or that repeats the character before it (observed: the pairs a combining
  grapheme joiner between them changes, and those that sort among the ASCII strings of their first character,
  `NameComparison.MayCombineWithAscii`: `k°` is `k` under `Tamazight_100_CI_AI`, `idー` is `idd` under
  `Latin1_General_100_CI_AS`, and `aーー` is `aaa`) leaves a name that has it settled only against itself. A rule for what each
  such character does to its neighbours was tried and was wrong three times over (a mark after a character that stands for
  ASCII, two marks in a row); no sweep reaches every sequence of them, so none claims less than this.
- The assumption is one switch, `NameComparison.AssumePlainWhereNotKnown`. Off, a name in a project with no collation is settled
  only where it is spelt exactly as the one it matches.
- A namespace that reading keeps free of names that differ only in case (a table's columns, a schema's objects, a body's local
  names; decision 0119) is still looked up ignoring case, now without trailing spaces (`NameComparison.Folded`): in such a
  namespace the collation can take a name for one entry at most, and a reference in another case is refused where case counts, unless
  it names an object that the source doesn't show. What changes an object or adds a claim to it allows for that (decision 0119, 29 Dec 2026).
- A derived table, CTE or view whose columns differ only in case is refused where case is ignored (8156, 4506), so its columns are
  listed where the collation is not known, and a reference in its own case is read as that one.
- A write followed through an alias or a CTE that the collation only may name counts each target it may be, and the name's own
  object, which claims less.

**Alternatives.**

- *Ignore case everywhere, with the error on pairs of decision 0119.* It is what haruspex did. It is wrong under a case-sensitive
  database for a reference in another case than its name that a scope further out also takes, and wrong under every collation for a
  trailing space, and neither shows as a pair.
- *Where the collation isn't known, settle only exact spellings.* Sound without the assumption. Most projects that ship as folders of
  scripts write names in more than one case, and every such reference would become unknown, with nothing the user could do but
  record the collation.
- *Model each collation's rules.* It would settle the 41 designators and names outside ASCII. That is the server's sort keys,
  versioned per collation, for names that are rare in an application's database.

**Reason.** The claims rest on what the server binds, and the binding rests on the collation. A project that records its collation
(a DACPAC, a `.sqlproj`, or `"collation"` in the config file for a folder) needs no assumption, and one that doesn't is assumed to be
the usual case, where ASCII names compare ignoring case or by it, either of which settles a name written as it is defined. The
unsettled answer keeps the rare cases sound without making the common ones unknown.

**In the code:** `NameComparison`; `NameMatch`; `DatabaseModel.Names`; `SchemaNames.Resolve` and `UnsureObjects`;
`Binder.Columns.cs`; `NameEnvironment.MayBeCtes`; `DmlTarget.Of`; `BoundQuery.Listed`.
