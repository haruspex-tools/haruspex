# A source gives its collation where what a caller sends is held in it

**Date:** 26 Dec 2026

**Decision.** The IR gives the database's default collation as the source's `collation` (0.49), but only in a document that has a `char` or
`varchar` a caller sends and the database holds in that collation.

- **That is a parameter, or a key of a parameter's inferred JSON** that a `WITH` column reads as one without a `COLLATE` of its own. An alias
  type counts as the type it is an alias of, and an `OUTPUT` parameter as any other. A table type's column gives its own collation already.
- **One rule decides it** (`IrDatabaseCollation`), for what writes a document and for what compares two, so that a comparison can't ask about
  a collation that was left out.
- **Left out, it says one of two things, which the document itself tells apart.** Where the document has such a type, the collation isn't known.
  Where it has none, nothing needs it. One not known is never taken to be the same as another.
- **The comparison reports a change of it** (`IrChangeKind.CollationChanged`) where both documents need it. Where one doesn't, the parameter's own
  change says what there is to say.
- **`check --baseline` judges a change of it once, for the database**, with the procedures the text goes to, not once for each parameter:

  | The collation before and now | Verdict |
  | --- | --- |
  | the same code page, or a UTF-8 one now where no type limits the length | fits |
  | a UTF-8 one now, where a type limits the length | refused: the length counts bytes, so text with a character past ASCII may be cut |
  | any other change of code page | refused: a character outside it is changed without an error |
  | known on one side only | a warning, HAR6049 |
  | known on neither | fits, and the command says that it wasn't compared |

  That is so where the text is a parameter, or a key at the same place that a `WITH` column reads, on both sides. Text becomes `varchar` elsewhere too: at a column at `'$'`, in a `CAST` of
  `JSON_VALUE`, or in JSON whose content is declared. The IR doesn't say so, and a document that has no other `varchar` a caller sends gives no collation, so a change of it is neither judged nor said.

  Unicode text that comes through a `varchar` parameter has lost what that code page lacks. A key of it now read as `varchar` fits only where both collations are known and lose no more, and a limited
  length only in a code page of a byte for each character: 50 `é` in UTF-8 are 25 in a `varchar(50)`.

  A `WITH` column that writes its own collation is part of the key's reads, and is a warning where its code page is another. The IR has no list of code pages: the
  command gives the fit the front end's (`IrFitOptions.CodePage`), so there is one copy of it.

**Context.** The code page of a `varchar` comes from its collation, and decides which characters it keeps: `日` sent to a `varchar(50)` arrives in
a database whose collation is `Japanese_CI_AS`, and is `?` in one of `Latin1_General_CI_AS`, without an error. The IR gave a parameter's length and
how it is counted, but not the collation, so two documents of the same procedure in the two databases were equal.

**Alternatives.**

- **The collation wherever it is known.** It is simpler to say, but every document of a project or a package would then hold something few of
  them use, and be labelled 0.49 for it.
- **The code page on each such type.** It says the same thing once for each parameter, and a change of the database's collation would be
  reported as many times.
