# What no release has carried changes without compatibility

**Date:** 2 Dec 2026

**Decision.** Before a setting or a code has been in a release, it may change with nothing kept for compatibility. Two cases
are decided here.

- **The config file's key `json` on `columns`, `parameters` and `functions` is now `jsonSchema`**, the word the SQL uses for the
  same declaration (the extended property `haruspex.jsonSchema`). The old key is refused as any unknown key is (HAR3004), and its
  message says what it became: `"json" is now "jsonSchema"`. No error that the declaration needs `jsonSchema` follows it, since
  the user has written the key, under its old name. The `json` that names a result's encoding in `results`
  (`{ "json": schema }`) and in a `haruspex.results` property is another thing, a result as `FOR JSON` writes it, and stays.
- **A diagnostic code no release has carried may be removed instead of retired.** Its declaration and page go, and its number
  is still never given out again. HAR1006 is the one removed so far: it was dropped on 14 Nov 2026, before it reached `main`, when
  the case it reported came to be read. This amends [decision 0036](0036-diagnostics-have-stable-codes.md), which says a code
  is retired, never removed; that holds for every code a release has carried.

**Context.** One declaration had three words: `json` in the config file, `haruspex.jsonSchema` in the SQL, and `schema` in the IR.
`json` also names a result's encoding in the same file, so a reader of `{ "json": "orders.schema.json" }` had to know which block
it was in to know what it meant. No release of haruspex has been made, so no user's config holds the old key. The maintainer,
1 Dec 2026, on the rename: "I think we don't have to worry about backward compatibility with no users yet."

A code retired keeps its declaration, its page and a line in the diagnostics table, so that a user who met it can still look it up.
A code no release carried was never met by a user, and keeping its page would describe something no build ever reported.

**Alternatives.**
- *Read both keys for a while, warning on `json`.* That is compatibility for configs that don't exist, and a second path through
  the reader, its schema and its tests, kept until someone remembers to remove it.
- *`schema`, the IR's word.* It is shorter, but `schema` is already a key of the config file (`schemas`, a SQL schema's settings),
  and `jsonSchema` is what a team that names its schemas in the SQL already writes.
- *Rename `results`' `json` too.* It says what a result is, JSON rather than rows, beside `rowset`; it names no schema file.
- *Retire every code, released or not.* It keeps pages for codes no one could have seen, and HAR1006 had none to keep.

**Reason.** One thing has one name in every place a user writes it, and the cost of renaming is lowest before anyone depends on
the old name. Retirement exists for users who met a code; where there were none, a gap in the numbers with this record is
enough.

**See also:** [`docs/configuration.md`](../configuration.md#json-stored-in-a-column-columns);
[the diagnostics README](../diagnostics/README.md).
