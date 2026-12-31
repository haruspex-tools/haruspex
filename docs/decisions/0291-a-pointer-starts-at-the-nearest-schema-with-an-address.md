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

**What isn't read.** Each of these leaves a declaration unused, as a dialect haruspex doesn't read does:

- A `$ref` with a file name, under a schema with its own address.
- A `$ref` with the name of another file, in a file that holds a schema with that address. Both are resolved against the addresses around them, the root's included, and the root is a schema held too. An address in a place
  haruspex doesn't know to be a schema counts, so that none is missed.
- A pointer that names nothing from the schema with the address, but does from the root. If it names nothing from either, it is an error, as before (HAR3113).
- A pointer under an address that two schemas of the file have. `"$id": ""` and `"$id": "#"` repeat the address around them.
- A pointer under an `$id` that is no string or no URI, that has a fragment its draft gives no meaning, or that stands where haruspex doesn't know the value to be a schema.

An address no `$ref` depends on changes nothing.

**A service's schemas** ([decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)): one with an address inside its document is still unknown. So now is one in draft 4 with `id`, and a `$ref` with the name of another file or a URL
where its own file holds a schema with that address. A draft 4 file's own `id`, at its root, no longer makes its response unknown.

**Alternatives.**

- *Leave every schema with an address unread.* Simpler, but a pointer that starts there has one meaning in every draft.
- *Read the schema a file holds when a `$ref` names its address.* It would type files that bundle others. It is more than the wrong types need, and can be added.
- *An error in place of the warning*, as for a `$ref` to the network. A project that runs today would stop, for a schema that may be right in every other part.
- *A code of its own.* What the user sees and does is the same as for a dialect not read: the declaration isn't used, and the schema is what to change.

**In the code:** `SchemaHome` and `SchemaAddresses` in Config, which `DeclaredSchema`, `DeclaredSchemaCheck` and `OpenApiSchemas` ask.
