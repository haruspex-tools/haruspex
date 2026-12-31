# A file may hold the schema an address names

**Date:** 31 Dec 2026

**Decision.** In a JSON Schema you declare, a `$ref` that names the address of a schema in the same file is read as that schema. So is one written as a URL or a URN, which nothing is fetched for. Where haruspex can't be sure that the `$ref`
means it, the declaration isn't used, as before (HAR3153).

**Context.** Tools that bundle files put each one under `$defs` with its `$id`, and leave each `$ref` as it was. [Decision 0291](0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md) counted those addresses, but read no schema by one:

| A `$ref`, where the file holds the schema named | Before | Now |
|---|---|---|
| `https://plans.example/part.json`, `urn:example:part` | an error (HAR3112) | the schema held |
| `part.json` | not used (HAR3153) | the schema held |
| `https://plans.example/plan.json#/$defs/s`, the file's own address | an error (HAR3112) | its own `s` |

**What each draft says** of a `$ref` to a schema the tool already has:

| Read as | |
|---|---|
| draft 4 ([sections 7.2.3 and 7.3](https://datatracker.ietf.org/doc/html/draft-zyp-json-schema-04#section-7.2.3)) | a tool may use it, but must be able to fetch the one named instead |
| draft 6 ([section 9.2.2](https://datatracker.ietf.org/doc/html/draft-wright-json-schema-01#section-9.2.2)) | tools should be able to find a schema by the address it gives itself, and an address never names more than one |
| draft 7 ([section 8.3.2](https://datatracker.ietf.org/doc/html/draft-handrews-json-schema-01#section-8.3.2)), 2019-09 ([section 8.2.4.6](https://datatracker.ietf.org/doc/html/draft-handrews-json-schema-02#section-8.2.4.6)), 2020-12 ([section 9.2](https://datatracker.ietf.org/doc/html/draft-bhutton-json-schema-01#section-9.2)), OpenAPI 3.1 | it should be used |

OpenAPI 3.0 and Swagger 2.0 have no such address, so nothing changes there.

**How it is found.** The `$ref`, without its fragment, is resolved against the nearest address around it: a schema's, or its file's. If exactly one schema in the file has that address, it is the one named, and a fragment is a pointer from it. This comes
before any file is looked for. Otherwise all is as it was. Two addresses are the same where RFC 3986 takes them to be, so `%7E` is `~` and the case of a host doesn't count. .NET also takes text that is no URI, such as `a\b.json`: there
only the same text is the same address.

**An address is sure** only where all of these hold. One that isn't still counts, and gives HAR3153:

- It is in a place that holds a schema in its draft. In an OpenAPI 3.1 document that is `components/schemas`, and what is in it.
- Nothing around it is beside a `$ref` up to draft 7: the draft ignores all that stands there, so `definitions` next to a `$ref` at the root holds nothing sure. A URL there isn't read either, though the schema held is the only one haruspex
  could read, so that this is one rule.
- It is a URI without a fragment, or with an empty one, and isn't written as `file:`, which would match by where the project is.
- The dialect around it, or the one the schema itself names, is one haruspex reads. In another, `id` counts as well as `$id`, since draft 3 writes `id`.
- It isn't itself beside a `$ref` up to draft 7. Some tools write one there for a file that is only a `$ref`. The `$ref` beside it is read as before.

What `default`, `enum`, `const` and `examples` hold is data, and gives no address. Draft 4 has neither `const` nor `examples`, so an `id` in one there might be an address, which isn't counted.

**Where two match:**

| Two that match | |
|---|---|
| two schemas in the file, or one and the file itself | HAR3153: no draft says which |
| a schema held and a file beside this one, from draft 6 on | the schema held |
| the same in draft 4, for a `$ref` written as a relative one | HAR3153, whether or not the file is there: a tool may take either |
| the same in draft 4, for a URL or a URN | the schema held: the other is fetched |
| a schema with the address its own `$ref` names, from 2019-09 on | HAR3153: by the text it names itself, which nobody means |

**A type can change though no file did.** A declaration that read the file beside now reads the schema held. The two are usually one schema, but a bundle may be older than its parts. So where the file is there and holds another schema, a
warning says which is read (HAR3154). It isn't given for a copy that the same draft reads: the same JSON but for `$id`, `id` and `$schema`. The file affects that warning alone. The type doesn't depend on it, and the IR doesn't record it.

**Across files.** A file may refer to a second, and that one to a third. Two things then make a `$ref` doubtful, and both were typed from the file on disk with no warning:

- **An earlier file holds the schema.** `plan.json` holds one with `"$id": "part.json"` and refers to `other.json`, which refers to `part.json`.
- **A file without an address has the one it was reached by** ([RFC 3986, section 5.1.3](https://datatracker.ietf.org/doc/html/rfc3986#section-5.1.3)). If `plan.json` is `https://plans.example/plan.json`, the `other.json` it refers to is
  `https://plans.example/other.json`, and its `part.json` may be a schema it holds as `https://plans.example/part.json`.

So a `$ref` is resolved from each address its file may have: its place on disk, and each it was reached by. It is looked for in its own file and in each one on the way. If each address gives the same schema in its own file, and no file on the way
has another, that schema is read. If none gives any, all is as before. Anything else is HAR3153. The root of an earlier file doesn't count where the `$ref` finds that very file on disk, so a file may refer back to one that refers to it.

A file that another branch of the declaration reads isn't on the way, and isn't looked in. The drafts let a tool use any schema it has been given, but which it has been given by then depends on the order it reads them in.

**A service's schemas** stay unknown where they have an address of their own ([decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)), and nothing is fetched for a `$ref` to one.
