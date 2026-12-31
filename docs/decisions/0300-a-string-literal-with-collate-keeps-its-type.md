# A string literal with COLLATE keeps its type

**Date:** 31 Dec 2026.

**Decision.** A string literal directly followed by `COLLATE` is typed as the literal in brackets is.

| Literal | Type | Value |
|---|---|---|
| `'ab' COLLATE …`, ASCII | `varchar(2)`, not null | not claimed |
| `N'ab' COLLATE …` | `nvarchar(2)`, not null | `ab` |
| `'é' COLLATE …`, beyond ASCII | unknown, since its length in bytes depends on the database's code page | none |

- **Everywhere a literal is read**, a column of `VALUES` included.
- **The collation decides what a value equals, not what it is.** So the value of an `N` literal is kept, and a comparison under the collation proves nothing more.
- **A collation that takes no `varchar`**, such as `Assamese_100_CI_AS`, is typed too. SQL Server refuses to create the procedure (459), for the bare literal and the one in brackets alike, and haruspex warns of
  neither. The type is of a result that can't come.

**Context.** The bare literal was unknown, with the reason that it "is not ASCII", which was false of most. The same literal in brackets was typed.

The reason for leaving it out was that a collation may change the code page. That matters to a character beyond ASCII alone. Observed on SQL Server 2025
(`An_ascii_literal_keeps_its_characters_and_type_under_every_collation_that_takes_it`), and seen on 2022 by asking it the same outside the tests: in a database of code page 1252, one of UTF-8, a Japanese and a Chinese one, a literal of the ASCII characters keeps each
one, a byte each, under every collation that has a code page. NUL and the two line breaks weren't asked about. A collation without a code page refuses the literal. An `N` literal keeps its characters under every
collation. Queries that compare one with another that is equal to it only under the collation return the text as written (`A_literal_s_own_text_is_returned_whatever_its_collation_equals_it_with`).

**Alternatives.**
- *Correct the reason alone.* Two spellings of one value would still have different types.
- *Claim the value of an ASCII `varchar` literal.* It would be true. But a `varchar` under `COLLATE` has its type alone whatever it is, since a value beyond ASCII may change, and this would be a second rule for literals.
- *Warn of a collation that takes no `varchar`.* It is a refusal to be found wherever such a collation is named, not only at a literal.

**In the code:** `Typer.LiteralType`, `Typer.Collated` and `Typer.Literals`, which leaves a literal with `COLLATE` to the first two; the Inference README, "Expressions".
