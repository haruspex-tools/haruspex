# Text beside a value of the type json is JSON

**Date:** 25 Dec 2026

**Decision.** Where one result of a `CASE`, `IIF`, `CHOOSE`, `COALESCE`, `ISNULL` or `UNION ALL` is surely of the type `json`, the whole is JSON,
whatever strings stand beside it. What it holds isn't known unless what each result holds is, and it may be NULL only where a result may be.
A document it is written into stays JSON.

**Context.** SQL Server gives such an expression the type `json`, whichever result comes first, and converts each other one to it. Any string
type converts, an alias of one too, and so does a `vector`; every other type is refused (206), as is `ISNULL` of a string and `json` (257). Text that isn't
JSON makes the call fail (13609). It is never written into a document as it is, and never becomes NULL, inside `TRY_CAST` or
with `ANSI_WARNINGS` and `ARITHABORT` off
(`Text_of_any_type_or_a_vector_beside_json_is_converted_to_json_whichever_comes_first`,
`Text_that_is_not_json_beside_json_is_an_error_whatever_reads_it_and_never_null`). So every value that arrives is JSON.

It is the opposite of JSON held as text, where SQL Server writes the other text into a document as it is
([decision 0249](0249-a-document-is-json-only-where-no-value-may-be-written-raw.md)). So the rule asks for a value that is surely of the type
`json`. One that only may be is unknown, as before.

A masked column beside JSON is another matter: a caller without `UNMASK` gets the mask of the whole, whichever result it stands in
([decision 0118](0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md), as amended on 25 Dec 2026).

All of this was observed on SQL Server 2025, the first to have the type, at every level from 130 to 170.

**Alternatives.**

- *Claim JSON only where every result is known to be JSON.* It is as safe. It leaves `COALESCE(t.doc, @text)` unknown, and with it
  the document it goes into, though no call can give anything but JSON.
- *Warn that the text may fail the call.* A row whose text isn't JSON does fail, but whether there is one is in the data, and the SQL may be right
  for it. The unknown's note says that the text is converted and may fail.

**Reason.** A claim is about the values that arrive. A call that fails gives none.

**In the code:** `Typer.HeldAsTypeJson` and `Typer.OfOneTypeJson`, in `Typer.Case.cs`, and `Typer.SetOperations.cs`.
