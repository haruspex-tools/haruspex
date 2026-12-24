# A document is JSON only where no value may be written raw

**Date:** 24 Dec 2026

**Decision.** A value of unknown type says whether it is surely no JSON to SQL Server, surely JSON, or neither. Where it is neither, a JSON
document it is written into is unknown too, and the reason names the value. The two marks are false unless a rule sets them, so a rule
that forgets one claims less. A statement's own `FOR JSON` result is parsed whatever its type is, so there the procedure's results
can't be listed. `JSON_MODIFY` gives JSON only where its document is known to be JSON too. It isn't a warning: the unknown's note says why, and what to write instead.

**Context.** SQL Server decides once for an expression whether its result is JSON, and where it holds that JSON as text it then
writes the text each row gives as it is. `JSON_OBJECT('a': ISNULL(JSON_QUERY(c.j), 'abc'))` gives `{"a":abc}` where `j` is NULL,
with no error (`A_value_that_may_be_json_is_written_into_a_document_as_it_is`). The document was claimed as JSON all the same:
haruspex said that the property is unknown and that the document is JSON, so generated code called `JSON.parse` on text that
isn't JSON. A value passes through derived tables, views, inline functions and some casts to `nvarchar(max)` in the same way, so
the place that writes the document can't tell from the expression it sees.

Where one result is a value of the type `json`, SQL Server converts the others to `json`, so the document is JSON or the call
fails (13609). A value of unknown type doesn't say which of the two it is, so the document is unknown in both, and the reason
says only what holds for both (`The_advice_for_a_document_holds_for_json_held_as_text_and_for_the_type_json`): to write a
string, a cast to `nvarchar(max)` and `+ ''` together. The cast alone may leave JSON held as text as it was, and `+ ''` alone is
refused for the type `json` (402).

`JSON_MODIFY` was claimed to give JSON for any document. It reads a document held as text only as far as its path takes it and
gives the rest back as it is: of `[1]x` it gives `[1]x`, and of `{"k":abc}`, `{"k":abc}`, with no error. `JSON_QUERY` around the
document refuses both.

**What it costs.** A document is lost where its value can't be told to be safe, though every row may be good. In the public corpora that is one
procedure, the search of ProfilesRNS: it writes a column whose name differs in case from those it may mean, so haruspex leaves the
column unknown ([decision 0220](0220-names-are-compared-as-the-collation-compares-them.md)). No rule says of an unknown column that every
one it may mean is stored, so nothing says that it is safe, and the procedure's results are no longer listed. No document of the fixtures is lost. One field of
the JSON demos, which `dbo.InsertHero` makes by `JSON_MODIFY` of a parameter, is no longer claimed as JSON.

**Alternatives.**

- *Make the document unknown for any unknown value.* It is simpler and as safe, and it loses documents that are good: `JSON_QUERY` of a
  column gives JSON or an error whatever the column holds, and so four more documents of the fixtures would be lost.
- *Look at the expression where the document is written.* A view's column or a derived table's is only a name there.
- *Mark the values that may be raw, not those that surely aren't.* A rule that forgets the mark would then claim what isn't so.
- *Tell the type `json` apart in the reason.* The reason would be shorter, but it needs the type of a value whose shape isn't
  known, which nothing carries.
- *Warn of it.* The SQL may be right for the data it has. The note is there for whoever reads the unknown.

**Reason.** The claim that text is JSON is what generated code acts on without looking again. It has to hold for every row.

**In the code:** `UnknownShape.IsNeverRaw` and `UnknownShape.IsSurelyJson`, and `Typer.RawJson.cs`.
