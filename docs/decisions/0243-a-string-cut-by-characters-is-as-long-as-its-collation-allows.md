# A string cut by characters is as long as its collation allows

**Date:** 24 Dec 2026

**Decision.** `LEFT`, `RIGHT`, `SUBSTRING`, `STUFF`, `UPPER` and `LOWER` give a string as long as SQL Server makes it, which
allows for the widest character of the string's collation. Where that collation isn't known, and the width changes the length,
the value is unknown, and the reason says to declare `collation`. There are two exceptions. A column that the statement itself
sends to its caller is claimed as long as the widest character of any collation makes it, and no warning says so. And what
reads the string for a value that its length doesn't change, such as a number, is typed as if the length were known.

**Context.** The length of a `varchar` counts bytes and that of an `nvarchar` UTF-16 units, but these functions count
characters. `LEFT(v, 3)` is `varchar(3)` under a single-byte code page, `varchar(6)` under a double-byte one and `varchar(24)`
under UTF-8; `LEFT(n, 3)` is `nvarchar(3)`, `nvarchar(6)` under `_SC` and `nvarchar(12)` under version 140
(`A_string_cut_by_characters_is_as_long_as_its_collation_s_widest_allow`). Taking a character as one unit claimed too short a
length, and generated code refused good rows.

A length also decides values. `ISNULL(LEFT(v, 3), 'abcdefgh')` gives `abc`, `abcdef` or `abcdefgh`, by the collation
(`A_length_the_collation_decides_decides_what_isnull_keeps`), and `UNION`, `CASE` and `SELECT … INTO` keep the length too. So
the longest length isn't a safe claim of a value that something else reads: what is made from it would be claimed longer, or of
a different value, than the server's.

**A result's own column.** Nothing in the procedure reads a column that its own `SELECT` sends, so there a longer claim is only looser.
It holds for the outermost select list, with `DISTINCT`, `TOP`, `ORDER BY` or the statement's own `FOR JSON`, and not for a
branch of a set operation, a derived table, a view, a function, `OUTPUT` or `SELECT … INTO`. A caller can still cut the column:
under `INSERT … EXEC` it is unknown, and `WITH RESULT SETS` warns only of a cut that the shortest length would have too. A
procedure that passes the set on keeps the claim.

**What any length suits.** `TRY_CONVERT(int, RIGHT(code, 2))` is an `int` that may be NULL, whatever the collation, and so is
what is made from it. `LEN`, `DATALENGTH`, `CHARINDEX`, `PATINDEX`, `ASCII`, `UNICODE`, `ISDATE`, `ISNUMERIC`, `PARSE`,
`TRY_PARSE` and a conversion to a number, a bit, a date or time or a `uniqueidentifier` give one type and one nullability under
single-byte, double-byte, UTF-8, `_SC` and version 140 collations
(`What_reads_a_cut_string_for_a_number_or_a_date_is_of_one_type_under_every_collation`), and claim no value or range that the
length decides. They read the string at its longest, which matters in one place: a longer string has more decimal places to
lose as a `decimal`, so the claim of NULL under `NUMERIC_ROUNDABORT` holds for a shorter one too. It is an allow list, and what
isn't on it stays unknown: a conversion to a string, a binary, `xml` or a variant keeps or cuts by the length, and the upper
bound of `EDIT_DISTANCE` is the longer string's length. The string may reach its reader through `NULLIF`, `+`, a trimming
function or another cut, which change its length alone. A predicate (`=`, `LIKE`, `IN`, a `CASE`'s condition) reads no length
and was never affected.

**Which collation.** A width is known where every string that may give the expression its collation has the same one: each
column and `COLLATE` in it, and the database's. So which of them SQL Server chooses needn't be known. A relation records its
columns' widths, so that a derived table, a CTE, a view or a table variable keeps them, and so does a subquery, which has its one
column's. What a `CASE` or an `IIF` tests gives its result no collation, so nothing in it counts. A column of `OPENJSON` has the
collation written after it in the `WITH`, or else its document's. SQL Server ignores a `COLLATE` over a national string that
differs from the string's own only in `_UTF8`, so there the width of a `varchar` made of it is known only where both agree. A
temporary table's column without `COLLATE` has the collation of tempdb, which is the server's, so its width isn't known.

The names that `UNPIVOT` gives are of the collation the database compares its names by, whatever its columns' are
(`The_names_unpivot_gives_are_of_the_catalog_s_collation`), and a contained database's are of `Latin1_General_100_CI_AS_KS_WS_SC`.
Where neither the source nor `catalogCollation` says which it is, their width is known only where each collation it may be gives the
same ([decision 0248](0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md)).

**What it costs.** With no collation declared, a value made of a cut string outside that list is unknown where it was typed.
So is one made from a cut string that a derived table, a view, a function or a temporary table hands on, even a number: only
one made where the string is cut is typed. A result's own column is claimed longer: `LEFT(m.name, 3)` of a `varchar` may be up to
24 bytes long until `collation` is declared.

The fixtures and corpora show little of this. Of 9,660 result fields, none becomes unknown and eight are longer. One may now be
null, a variable that `+= LEFT(s.channel, 1)` fills, since nothing is proved of what an unknown value makes; three more that could
already be null name an unknown `RIGHT` as a further reason. But they hold few cut strings that anything reads, so a project that
takes codes apart will lose more than they do. Declaring the collation brings back every claim that it settles.

**Alternatives.**

- *Assume a single-byte collation.* It is the usual one, and wrong for the databases that need this most.
- *Claim the widest everywhere, with a mark that it isn't certain.* Every rule that reads a length would have to pass the mark
  on, and one that forgot it would claim what isn't so, with nothing to show it.
- *Unknown everywhere.* It is simpler and as safe, and loses the columns people write most.
- *Follow SQL Server's collation precedence.* It would settle more expressions that mix collations of different widths, which
  are rare.

**In the code:** `CharacterWidths`, `Typer.CharacterWidths.cs`, `ReadScope.Sent` and `ReadScope.LengthMoot`.
