# A schema is read by the draft it names

**Date:** 30 Dec 2026

**Decision.** A JSON Schema the user writes is read by the draft its `$schema` names: 4, 6, 7, 2019-09 or 2020-12, or OpenAPI 3.1's own dialect, which adds only annotations to 2020-12. A keyword the draft doesn't have isn't
read. A schema that names no draft is read as 2020-12. A declaration that reaches a schema in any other dialect isn't used, and a warning says so (HAR3153).

**Context.** `$schema` was ignored, and every file read as 2020-12. Most keywords haruspex reads mean the same in every draft. These gave a wrong type:

| The schema | Was typed as | What the draft says |
|---|---|---|
| draft 4, `"const": "x"` | `"x"` only | it has no `const`: any value |
| draft 4, `"items": false` | an empty array | `false` is no schema there |
| draft 7 or older, in a service's `unlisted`: `required` beside a `$ref` | a key that is always there | what stands beside a `$ref` is ignored |
| a dialect of someone's own | as 2020-12 | not known |

**What each draft lacks**, of what haruspex reads:

| Draft | Doesn't have |
|---|---|
| 2019-09 | `prefixItems` |
| 7 | that and `dependentRequired` |
| 6 | those, and `if`, `then` and `else` |
| 4 | those and `const`; a number as `exclusiveMinimum` or `exclusiveMaximum`; `true` and `false` as schemas, except for `additionalProperties` and `additionalItems` |

Such a keyword is a warning that names the draft (HAR3151), and the type is wider. Whether the declaration allows a value a procedure refuses ([decision 0183](0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md))
is asked by the same draft, and isn't known where such a keyword speaks. Draft 4's `integer` has no fraction and no exponent, so whether `1.0` or `1e2` is one isn't said either.

**Which `$schema` counts.** The nearest one of a schema that holds the schema read, from its file's root down. A pointer passes them too, and a file a `$ref` names starts again from its own root.

- Only a schema's own counts. A key of `properties`, `$defs` and the like may be named `$schema`, and what `default`, `const`, `enum` and `examples` hold is data.
- Where a pointer passes something haruspex doesn't know to be a schema, a `$schema` counts only if it is a string.
- An OpenAPI document's own is an editor's, and is ignored where a declaration's `$ref` points into the document.
- A draft's URI is taken with `http` or `https`, and with or without `#` at its end.

**A dialect not read** says nothing haruspex can use, whatever part of the declaration is in it:

| Declared | Result |
|---|---|
| a column, an endpoint's response, `unlisted` | its JSON is unknown, with the file and the dialect in the reason |
| a parameter, a CLR function, a procedure's results | as if not declared |

An entry of `procedures` that holds only such results does nothing, whether or not the procedure is selected or in the project. A `name` or `sets` beside them still stands, and is refused where it would be without them.

The IR doesn't record such a declaration, since no claim rests on it. A dialect in a definition no reference leads to changes nothing.

**A service's `unlisted`** ([decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)) is read by the same drafts:

- Up to draft 7, what stands beside a `$ref` is ignored, but for `writeOnly`, which counts in every draft. It only lets a key be left out, so counting it is never wrong. Any other declaration ignores what is beside a `$ref` in
  every draft, with a warning (HAR3152), which is wider.
- `const` in draft 4, `true` or `false` as a schema in draft 4, and a dialect not read each make the response unknown, with the reason. A keyword that is never checked there, such as `if`, stays a warning.
- A schema file an OpenAPI 3.1 document refers to is still unknown unless it is 2020-12 or OpenAPI 3.1's own dialect.

**`format`** is read in every draft, though `date` and `time` came in draft 7 and `uuid` in 2019-09. In every draft a validator may leave a format unchecked, and haruspex takes one as the author's word on the value.

**Alternatives.**

- *Read 2020-12 only, and leave any other draft unread.* Simpler, but most schemas in older drafts mean the same, and some tools write draft 4 by default. They would lose types that are right.
- *Stop the run at a dialect haruspex doesn't read.* A project that runs today would stop. Unknown, with a warning, says as much.
- *Type a column in such a dialect as any JSON.* It would be true, but it reads as what the declaration says.
- *Read a file without `$schema` as unknown.* Nothing in it says it is another draft, and the documentation has always said 2020-12.

**In the code:** `SchemaDialects` in Config, which `DeclaredSchema`, `DeclaredSchemaCheck` and `OpenApiSchemas` ask.
