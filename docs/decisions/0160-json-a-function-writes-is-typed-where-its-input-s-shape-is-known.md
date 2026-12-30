# JSON a function writes is typed where its input's shape is known

**Date:** 1 Dec 2026

**Decision.** `JSON_MODIFY(document, path, value)` holds the document's shape with the value written at the path, by the rules
observed, where the document's shape is known (a declared column, JSON built here, an earlier `JSON_MODIFY`, a literal document)
and the path is a literal haruspex reads. A key whose value may be NULL under a lax path is left out when null; one under a strict
path is always there. Anything else is unknown, saying which part isn't known: the path, the document's shape, or the shape after
the write; a call that always fails is unknown, saying so. A value whose JSON form isn't known makes the call unknown, since the
server may write it unquoted. `REGEXP_MATCHES`' `substring_matches` is an array of
`{"value", "start", "length"}`, an item for each group of a literal pattern, or one for the match itself when it has none, null
only for a group that may take no part (one beside an alternative, or optional by its own quantifier or a group's around it), and of
at least one item, each of which may be null, for any other pattern.

**Context.** Observed on SQL Server 2025 RTM-CU10 (`FunctionObservationTests.JsonModify.cs`):

- A key that is there is replaced in its place; one that isn't is added at the end of its object, spelled as the path spells it.
- Under a lax path a NULL value removes the key (and writes nothing where there is none), but in an array writes `null`, at an
  index and appended. Under a strict path it writes `null`.
- Under a lax path a step that finds no place (a missing key on the way, an index past the end, a step into a scalar or `null`, a
  key of an array, an index of an object) changes nothing; under a strict path it is an error (13608).
- `append` adds an item to an array, makes an array of the value at a missing key whose object is there, and otherwise changes
  nothing under a lax path and is an error under a strict one (13621). `$` alone is refused unless appended to (13619).
- The value is written as `FOR JSON` writes it: a string escaped, JSON (`JSON_QUERY`, a `FOR JSON` subquery, a constructor,
  `JSON_MODIFY`'s own result) nested, `bit` as `true` or `false`.
  A `CASE` of a column's string and `JSON_QUERY` is written unquoted where it gives the string, which makes text that isn't JSON.
- A path finds a key only as it is spelled, as a read does ([decision 0147](0147-a-key-a-writer-may-escape-may-be-missing-from-a-path.md)):
  where the document holds the key escaped, the value is added beside it, so the object holds the key twice.

And in `FunctionObservationTests.SubstringMatches.cs`: `substring_matches` holds an item for each capturing group, named or not, a
non-capturing group none, and the match itself when there is none; a group that takes no part gives `null` for all three keys:
one beside an alternative, or optional by `?`, `*`, `{0,…}` or a group around it, may; one with `+`, `{1,…}` or none never does.
`FOR JSON` nests it alone, under `JSON_QUERY`, through a subquery, a derived table, a constructor and a `json` variable, and
escapes it through an `nvarchar(max)` variable. Its group counts, for patterns of every form the counter reads, are compared with
the server's.

**Alternatives.**
- *Mark a key whose value may be NULL as optional, `IrPresence.Optional`.* It holds, but says less than the server does: the key is left out
  exactly when the value is NULL, which is what `FOR JSON` does and the IR already says (`IrPresence.OmittedWhenNull`).
- *Type a write where a key may be spelled otherwise as replacing it.* The server adds a second key instead, and JSON parsers
  disagree on which of two keys they keep, so the result is unknown, naming the key.
- *Type every item of a pattern with a group as nullable.* Sound, but a group outside every alternative and optional part
  always takes part, which the server never gives as null, so that would throw a guarantee away.
- *Count the groups of any pattern.* A pattern of a form not observed (`\Q…\E`, a lookahead the engine refuses, a bracket inside a
  class) is not counted, and gives the shape every pattern gives: at least one item, any of which may be null.
- *Claim `start` from 1 and `length` from 0.* A group that takes no part gives `null`, and an empty match at a string's end
  reported its start oddly in an earlier observation, so no range is claimed.

**Reason.** Each typed result holds for every value the server can give: where a write's outcome depends on what isn't known (a
key's spelling, a shape that refers to itself), the outcome is unknown rather than one of its possibilities. A declared column's
JSON is read, as it is everywhere ([decision 0093](0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md)), as
holding each key once. Typing the content makes `FOR JSON`'s nesting of both functions observable, so the tests now show it.

**Amended** (30 Dec 2026). A write at an index of an object is now unknown. What is said of it above holds on SQL Server 2025, and not on 2022
([decision 0293](0293-a-claim-is-made-only-if-it-holds-on-sql-server-2022-and-2025.md)).

**See also:** [built-in functions](../built-in-functions.md), "JSON paths and UNISTR" and "Regular expressions";
[decision 0097](0097-a-path-into-json-of-known-shape-is-walked-step-by-step.md);
[decision 0157](0157-a-function-claims-what-holds-wherever-its-value-is-read.md).
