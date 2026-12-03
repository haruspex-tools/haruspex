# A side may say optional

**Date:** 3 Dec 2026

**Decision.** A combined field's side, the field as one of the two databases gives it, may say `optional`: the key may be left
out whatever its value. This is IR 0.47, the first version after the reset at 0.46, and it is labelled by content
([decision 0162](0162-the-ir-is-reset-at-0-46-and-read-alone.md), [decision 0024](0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md)):
a document in which a side says `optional` is labelled 0.47, and every other document is labelled 0.46 and written byte for byte
as before. A reader reads both, and refuses a side that says `optional` in a document labelled 0.46, by the side's path, and the
label 0.47 on a document in which no side does, by the label's. The schema of 0.47 says the same, so the two agree. The
write-time check ([decision 0164](0164-every-file-haruspex-writes-is-checked-against-its-schema.md)) checks a document against the
schema of its own label, so `Haruspex.Schemas` holds the schema of each version the reader reads.

A side says `optional` in two cases:

- **A database's own field is optional.** Since 0.28 a key that a column's declared JSON schema doesn't require is `optional` in
  that database's own document: the application that wrote the JSON may have left it out. Its side is that field, as it is.
- **The baseline's side stands for types that send the key in two ways.** One combined type may accept several of the baseline's
  types, as a candidate's row accepts the rows of a branch the candidate removed beside its own
  ([decision 0078](0078-the-ir-says-where-each-field-came-from.md), amended). Where one of them sends the key as null
  (`FOR JSON PATH, INCLUDE_NULL_VALUES`) and another leaves it out when null (`FOR JSON PATH`), the baseline may do either, and
  only `optional` is true of both. The joined side is `always` where each always sends the key, `omitted-when-null` where each
  leaves it out when null or always sends it and never null, and `optional` otherwise.

**Context.** At 0.46 a side could say only `always` or `omitted-when-null`: the schema's vocabulary, the reader and `IrFieldSide`
all held that a side is one database's field and only a combined field is optional, which had been false since 0.28. So a field
whose side was one of the cases above couldn't be written. Before 2 Dec 2026 `generate` wrote such a side anyway, from one branch
alone, or wrote `optional` and was stopped by the write-time check (HAR6045). From 2 Dec 2026 the object was left out and said as
HAR6046. That left out procedures that hadn't changed, for either cause:
- **A value of two shapes.** Combined with itself, the type of one shape meets the baseline's types of both, and a key that
  only the other shape's declared schema has and doesn't require needs an `optional` side. The `parcels` and `tariffs` fixtures
  left out six procedures so: a route's stop is a depot or an address, whose schema doesn't require `line`, and a REST response's
  body is a plan or a problem, whose OpenAPI schema doesn't require `status`.
- **A procedure's branches that send a key two ways.** Combined with itself, an `IF`/`ELSE` whose branches return the same rows
  by `FOR JSON PATH`, one with `INCLUDE_NULL_VALUES` and one without, meets both of the baseline's with one type. No fixture or
  corpus reaches it; the tests invent one.

HAR6046 was never released, so it is removed, not retired
([decision 0163](0163-what-no-release-has-carried-changes-without-compatibility.md)).

**Alternatives.**
- *Keep leaving the object out.* It is sound, since it claims nothing, but it drops procedures whose combined function works
  against both databases, for want of a way to say how their field was made.
- *One baseline side per partner type*, each naming its type. That says exactly which branch sends the key which way, but it is
  a larger change to the format, which no reader yet needs, and it still needs `optional` for a database's own optional field.
- *Label every document 0.47.* One label is simpler for the reader, but every committed IR would change for a property that
  almost none hold, and a reader of 0.46 would stop reading documents that say nothing new. Decision 0162 settled that a version
  after the reset is labelled by content.
- *Check every document against the newest schema.* 0.47's schema reads 0.46 too, so it would pass every document, but a document
  labelled 0.46 is published as one that 0.46's schema allows, and only checking it against that schema keeps the promise.

**Reason.** A side says what its database does, and `optional` is what each case's database does. Labelling by content keeps
every document that holds no such side exactly as it was, so a reader of 0.46 loses nothing.

**Amended** (3 Dec 2026). A union's variants now pair one to one
([decision 0167](0167-a-union-s-variants-pair-one-to-one.md)), so neither procedure of the context, combined with itself, needs
an `optional` side any more: each branch meets its own. A side still says `optional` where a database's own field is optional
and the field needs a side, and where the baseline's types behind one side send a key both ways, as when the candidate removed
the branch that sent it as null.

**In the code:** `IrDocument.Version`, `IrDocument.ResetVersion`, `IrDocument.ReadableVersions`, `IrFieldSide.Joined`,
`IrJsonWriter`, `IrJsonReader`, `IrJsonSchema` and `IrCombination` in `src/Haruspex.Ir`; `HaruspexSchema.IrByVersion` in
`src/Haruspex.Schemas`; `OwnSchemas` and `Generate` in `src/Haruspex.Cli`; `IrJsonReaderTests`, `IrVersionTests`,
`IrCombinationTests`, `GenerateBaselineTests`, `HaruspexSchemaTests` and `IrReaderSchemaAgreementTests`.
