# A pointer starts at the nearest schema with an address

**Date:** 30 Dec 2026

**Decision.** A schema inside a file may give itself an address: `$id`, or `id` in draft 4. A `$ref` with only a pointer (`#/$defs/s`) under such a schema starts at that schema, and not at the file's root. Where haruspex can't be sure
which schema a `$ref` names, the declaration that reaches it isn't used, and a warning says so (HAR3153).

**Context.** `$id` was ignored, so every pointer started at the file's root, and every `$ref` with a file name was read from that file. These gave the type of another schema, with no warning:

| The schema | Was read as | What it means |
|---|---|---|
| `"$ref": "#/$defs/s"` under a schema with its own `$id` | the root's `s` | the `s` of that schema |
| `"$ref": "other.json"`, in a file that holds a schema with `"$id": "other.json"` | the file | the schema held |
| `"$ref": "other.json"` under `"$id": "sub/in.json"` | the file beside this one | the one in `sub` |

**The keyword** depends on the draft ([decision 0289](0289-a-schema-is-read-by-the-draft-it-names.md)):

| Read as | Address | Beside a `$ref` |
|---|---|---|
| draft 4 ([section 7.2](https://datatracker.ietf.org/doc/html/draft-zyp-json-schema-04#section-7.2)) | `id` | ignored |
| drafts 6 and 7 ([section 8.2](https://datatracker.ietf.org/doc/html/draft-handrews-json-schema-01#section-8.2)) | `$id` | ignored |
| 2019-09, 2020-12 ([section 8.2.1](https://datatracker.ietf.org/doc/html/draft-bhutton-json-schema-01#section-8.2.1)), OpenAPI 3.1 | `$id` | counts, for that `$ref` too |
| OpenAPI 3.0, Swagger 2.0 | none | |

- **A fragment alone** (`"$id": "#item"`) is a name up to draft 7, and moves nothing.
- **A pointer from outside that crosses an address** names the schema at that place, and what is there is read from its nearest address. The later drafts let a tool refuse such a pointer, but none gives it
  another meaning ([section 9.2.1](https://datatracker.ietf.org/doc/html/draft-bhutton-json-schema-01#section-9.2.1)).
- **A key of `properties` named `$id`**, and what `default`, `const`, `enum` and `examples` hold, give no address.
- **A file's own address, at its root,** moves none of the files its `$ref`s name. A relative one is the file beside it, as [decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md) says.

**Since [decision 0302](0302-a-file-may-hold-the-schema-an-address-names.md)**, a `$ref` that names a schema its own file holds is read as that schema where that is sure. The first two cases below are now only those where it isn't.

**What isn't read.** Each of these leaves a declaration unused, as a dialect haruspex doesn't read does:

- A `$ref` with a file name, under a schema with its own address.
- A `$ref` with the name of another file, in a file that holds a schema with that address. Both are resolved against the addresses around them, the root's included, and the root is a schema held too. An address in a place
  haruspex doesn't know to be a schema counts, so that none is missed. In a dialect it doesn't read, `id` counts as well as `$id`: draft 3 writes `id`.
- The same across files: where `plan.json` holds a schema with `"$id": "part.json"` and refers to `other.json`, a `$ref` to `part.json` there may name that schema. And a file without an address has the one it was reached by
  ([RFC 3986, section 5.1.3](https://datatracker.ietf.org/doc/html/rfc3986#section-5.1.3)), so what its own schemas and its `$ref`s name is worked out from that too. A file may still refer back to one that refers to it.
- Up to draft 7, a `$ref` that names an address written beside another `$ref`. The draft ignores it there, but tools that bundle files write one.
- A pointer that names nothing from the schema with the address, but does from the root. If it names nothing from either, it is an error, as before (HAR3113).
- A pointer under an address that two schemas of the file have. `"$id": ""` and `"$id": "#"` repeat the address around them.
- A pointer under an `$id` that is no string or no URI, that has a fragment its draft gives no meaning, or that stands where haruspex doesn't know the value to be a schema.

An address no `$ref` depends on changes nothing.

**A service's schemas** ([decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)): one with an address inside its document is still unknown. So now is one in draft 4 with `id`, and a `$ref` with the name of another file or a URL
where its own file holds a schema with that address. A draft 4 file's own `id`, at its root, no longer makes its response unknown.

**An OpenAPI document a declaration points into** is read by its own rules too. It was read as 2020-12, so `const` counted where OpenAPI has no such keyword, and a value that may be null was typed as never null.

| Document | Its schemas are read as |
|---|---|
| [OpenAPI 3.0](https://spec.openapis.org/oas/v3.0.3#schema-object) | draft 4, with `nullable` |
| [Swagger 2.0](https://spec.openapis.org/oas/v2.0#schema-object) | draft 4, without `anyOf`, `oneOf` and `not` |
| [OpenAPI 3.1](https://spec.openapis.org/oas/v3.1.0#schema-object) | the dialect its `jsonSchemaDialect` names, or 2020-12 where it names none |
| any other version | not read: the declaration isn't used (HAR3153) |

- **A file the document refers to** that names no `$schema` is read by OpenAPI 3.0's or Swagger 2.0's rules, as a service's is. `jsonSchemaDialect` speaks for its own document alone. So one file may be read by two sets of rules in one declaration.
- **`$schema` and `$id`** count from 3.1 on. Before, OpenAPI has neither keyword.
- **`nullable: true` allows null**, beside a `$ref` too, as for a service. The text allows it only beside a `type`, and another keyword there, such as `enum` or `allOf`, may still refuse null. Reading it wider never refuses a value that comes.
- **Null is an error in three places** in any declared schema: at the top of a procedure's JSON (HAR3104), in a key of it that may be left out (HAR3110), and at the top of a column's, a parameter's or a function's JSON
  (HAR3115). `nullable` is an error there only where the text itself surely allows null. Where only the wider reading does, or a keyword beside it or around it may refuse null, it is ignored, with a warning. On a rowset's row it is ignored, since a row is never null.
- **`example`, `externalDocs`, `xml`, `discriminator` and `x-` keys** are annotations there, and give no warning.
- **A key `required` lists may still be left out**, where OpenAPI says it is only read (`readOnly`) or only written (`writeOnly`). OpenAPI 3.0 applies `required` to such a key in one direction alone, and Swagger 2.0 never sends a
  `readOnly` one in a request. In 3.1 both are annotations. So the key is optional:

  | What is declared | OpenAPI 3.0 | OpenAPI 3.1 | Swagger 2.0 |
  |---|---|---|---|
  | an endpoint's `response`, which is a reply | `writeOnly` | `writeOnly`, as for a service | neither |
  | the JSON of a column, a parameter, a function or a procedure, which may be a request or a reply | either | neither | `readOnly` |

  Any schema that may apply to the key may say so, by a `$ref`, a branch or a pattern, and one that can't be read is taken to. The document that counts is the one `required` is in, or that led to it. The mark may be in any file. A rowset's columns are always there, since the server sends each one.
- **Whether the declaration allows a value** isn't said of an object without such a key, of a null where `nullable` is written, nor of anything that rests on a keyword the version lacks.

**Alternatives.**

- *Leave every schema with an address unread.* Simpler, but a pointer that starts there has one meaning in every draft.
- *Read the schema a file holds when a `$ref` names its address.* It would type files that bundle others. It is more than the wrong types need, and can be added.
- *An error in place of the warning*, as for a `$ref` to the network. A project that runs today would stop, for a schema that may be right in every other part.
- *A code of its own.* What the user sees and does is the same as for a dialect not read: the declaration isn't used, and the schema is what to change.

**In the code:** `SchemaHome` and `SchemaAddresses` in Config, `SchemaDialects.AtRoot` for an OpenAPI document, and `AppliedSchemas` for the keys that may be left out, which `DeclaredSchema`, `DeclaredSchemaCheck` and `OpenApiSchemas` ask.
