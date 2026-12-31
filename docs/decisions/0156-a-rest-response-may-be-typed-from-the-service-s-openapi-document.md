# A REST response may be typed from the service's OpenAPI document

**Date:** 29 Nov 2026

**Decision.** A service entry in the config file (`services`) names the URL the SQL calls a service at and the service's OpenAPI
document, a local file or a URL. Each operation of the document declares an endpoint, as an `endpoints` entry does
([decision 0140](0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md)). Its URL is the service's followed
by the operation's path, and its response is the union of the JSON every status it lists may hold. An operation whose responses
the document doesn't give for every status, or gives in a form haruspex can't read exactly, is unknown, saying why.

- **The form.** `"services": [{ "url": "https://gateway.example/billing", "openapi": "openapi/billing.json" }]`. `url` is an
  `https` URL with its host and any path a gateway puts before the service's own, without a `{name}`, a query or a fragment; a
  `/` at its end is dropped. `openapi` is a JSON document of OpenAPI 3.0 or 3.1: a file relative to the config file, or a URL.
  `unlisted`, if given, is a JSON Schema file of the body of a status the document lists no response for (below).
- **The URL is the service's, never the document's.** The document's `servers` are never read: a gateway, a proxy or another
  deployment calls the service at another URL, and the SQL says which. An operation or a path that names `servers` of its own
  may not be under `url`, so it is unknown.
- **Matching.** An operation's URL is matched as an endpoint's is: the scheme and host without case, the rest exactly, and a
  `{name}` one segment, never empty, never `.` or `..`, holding none of `/`, `?`, `#`, `&` or `=`. A name the document writes
  with other characters (`{plan-id}`) is written with `_` for each (`{plan_id}`), since only its place matters. An OpenAPI
  path holds no query, which belongs to its operation's parameters, so any query may follow it: `…/plans?tier=basic` is
  `GET /plans`. A call that more than one operation may match is unknown, as for endpoints. OpenAPI says a path without names
  is matched before one with them (`/plans/current` before `/plans/{id}`), but the service routes the call, not the
  document, so haruspex claims neither. Only `get`, `put`, `post`, `delete` and `patch` are read: an endpoint is declared for
  those.
- **Beside `endpoints`.** Both may be given. An endpoint whose method and URL are an operation's, its names aside, takes the
  operation's place: it is the person's word on what that operation sends, as for a gateway that changes the reply. Any other
  overlap is two matches for a call that may reach both, which is unknown.
- **What every status holds.** `result` is the body of a reply of any status (decision 0140), so an operation's response is
  the union of the schemas of every status it lists, each range (`4XX`) and `default` included, under every media type. SQL
  Server parses a body that is a JSON object or array whatever its `Content-Type` (observed, a reply with none
  included), so a schema under `text/json`, `text/plain` or `application/xml` may be the body's as well as one under
  `application/json`, and joins the union; the inference keeps only what may be an object or an array, since any other body
  fails a call that accepts JSON (11558). A media type without a schema may hold any JSON.
- **A response without content says nothing of the body.** OpenAPI lets a response give only its description, and a missing
  `content` is not a promise that no body comes: "Unexpected error" as a `default` with no content is common. So a status
  listed without content, a range or `default` included, is read as one the document doesn't list (below): `unlisted` speaks for
  it where the service gives one, and the operation is unknown otherwise, naming the status. The exceptions are the statuses
  HTTP itself gives no body: 1xx, 204, 205 and 304.
- **A status the document doesn't list.** A reply may have a status the document doesn't list: a gateway's 401 or 429, a
  platform's 500, a proxy's 502. Without `default`, the document says nothing of such a body, so the operation's response is
  unknown, saying which statuses it lists. The service's `unlisted` declares such a body, once for every operation, and joins
  the union; `default` in the document does the same for its operation. Most documents give no `default`, so `unlisted` is the
  usual way to say what a gateway's errors hold. A declared response is checked at runtime, as every
  declaration is, so a reply whose body the union doesn't allow fails the generated validator, loudly, never silently.
  `haruspex explain` names the document and the operation the type came from.
- **Translating a schema, exactly or not at all.** A schema is rewritten into the JSON Schema 2020-12 that declarations read
  ([the subset](../configuration.md#the-json-schemas-a-declaration-reads)), and read as an endpoint's response is.
  - OpenAPI 3.0's `nullable: true` allows null, also beside `$ref` or `allOf`: 3.0 says the siblings of `$ref` don't apply, but a
    service whose document writes `nullable` there may send null, and allowing it is wider than the document, never narrower.
  - A 3.0 `type` is one name; anything else is unknown. 3.0 has no `const`.
  - A key that is `writeOnly` is sent in a request, not a reply, so a reply may leave it out whatever `required` says. Any
    schema that applies to the key may say so, so each schema is rewritten with the others that apply to the same value beside it (`OpenApiSchemas.Applying`): what a `$ref` names, each branch of
    `allOf`, `anyOf` and `oneOf`, and what is under `if`, `then`, `else` and `dependentSchemas`, whether or not its condition holds. What is under `not` says nothing. One branch of a
    union says nothing of another's keys, since each is a type of its own. A schema under `patternProperties` speaks for every key, since a pattern isn't matched with a name: haruspex
    doesn't read ECMA-262's regular expressions, and .NET's differ from them. That is wider than the document, never narrower.
    A `$dynamicRef`, or 2019-09's `$recursiveRef`, isn't followed: where the schema it names may speak for a key, the response is unknown.
    A `discriminator` is not followed: where a reply declared as a base type may be a subtype, a key that only the subtype marks `writeOnly` is still required, though the reply leaves it out.
  - `readOnly`, `discriminator`, `example`, `xml`, `externalDocs`, `deprecated` and `x-` extensions are annotations: they change
    no value's validity.
  - `allOf` is one object of its branches' keys where each branch is an object schema of `properties` and `required` alone, and
    a key two branches give has the same schema in both. Any other `allOf` is unknown.
  - OpenAPI 3.1 is JSON Schema 2020-12 as it is, with the same `allOf`, and a schema in any other dialect is unknown.
    A 3.1 document names its dialect in `jsonSchemaDialect`, a schema file it refers to in `$schema`, and a schema may name its own. OpenAPI 3.1's own dialect
    (`https://spec.openapis.org/oas/3.1/dialect/base`) is read too, since it adds only annotations. In an older one a keyword may mean something else: in draft 7, what stands beside a `$ref` doesn't apply.
    What a pointer reaches inside a schema that names a dialect, or has an `$id`, is read in that dialect and resolved against that address, so it is unknown too.
    `nullable` is no keyword of 3.1.
  - Every `$ref` is followed and written in place: within the document, to another file relative to it, or to a URL, fetched. A
    file that declares no OpenAPI version is read in the version of the document that refers to it. A schema that refers to
    itself is unknown, since a recursive one isn't supported yet. A `$id` inside a document gives a schema an address of its
    own, against which the references beneath it resolve, which haruspex doesn't follow, so it is unknown; a document's own
    `$id`, at its root, changes nothing. A reference to `http` is followed only from a document fetched over `http` from this
    machine: a document from elsewhere can't send haruspex to a port of this machine.
- **A keyword not translated.** An assertion that only refuses values (`minimum`, `pattern`, `uniqueItems`, `not`, `if`, `then`,
  `else`, …) is not checked, and is warned of once for the document for each keyword (HAR3151), as in any declared JSON Schema.
  This is sound because a JSON Schema's keywords are conjoined: a value is valid only where every keyword accepts it, so leaving
  one out can only accept more values, never fewer, unless another keyword's reach depends on it. Two do: `prefixItems` limits the
  items that `items` speaks for, and `patternProperties` the keys that `additionalProperties` does. So a keyword that isn't
  translated is kept by name, and beside one of those two every item is any JSON, or the object stays open. `not` and `if`, `then` and `else` are no exception, since each only adds a
  condition the value must also meet. The type is then wider than the document's, and every value the document allows passes it. Any other keyword, one neither of JSON Schema nor of OpenAPI, and not an `x-` extension, may allow
  values the type would refuse (a misspelt `nullable`, or `nullable` in 3.1), so it makes the operation's response unknown,
  naming it.
- **A URL is a fetch, on every run.** The document is fetched with the platform's HTTP client, sending no credentials and no
  cookies, over `https`, or over `http` from the machine itself only (`localhost`, `127.0.0.1`, `::1`), within 30 seconds. A
  fetch that can't connect, a status other than 2xx and a document that isn't JSON are errors naming the URL, which stop the
  run: never an unknown, and never an earlier copy. So is every other way a fetch fails, a connection reset or a reply cut
  short among them: the message names what went wrong, and no exception escapes the config reader. No redirect is followed:
  the IR names a document by the URL the config file writes, so a redirect is an error naming where it points, and the person
  names that URL instead. A redirect followed could leave `https` or reach another host while the IR named the first URL. A
  local file is the reproducible form, and the documentation says so. Swagger 2.0 is not read (an error saying so): its
  schemas, media types and bodies are written in other places, and reading it as OpenAPI 3 would claim what it doesn't say.
- **YAML, for an OpenAPI document only** (the maintainer, 29 Nov 2026: "Yes, add YAML", kept "as contained as possible"). JSON is
  preferred. A document whose name, or URL's path, ends in `.yaml` or `.yml`, or that is served as YAML, is read as YAML, and so
  is a document its `$ref`s reach, which is part of it; the config file, schema files and `unlisted` stay JSON only. One type
  reads it, `YamlDocumentReader` in a project of its own, the only one that refers to YamlDotNet, which uses that library's
  parser alone, never its object mapping, which reflects, so the Native AOT build has no warning. It turns the YAML into the JSON a
  JSON document of the same content would be, which the rest reads as it reads JSON:
  - A plain value is typed by YAML 1.2's core schema: `null`, `Null`, `NULL`, `~` and nothing are null; `true` and `false` in
    their three cases are booleans; integers (decimal, `0o` octal, `0x` hexadecimal) and floats are numbers; anything else is a
    string. So `yes`, `on` and `no`, YAML 1.1's booleans, are strings, and `0123`, YAML 1.1's octal, is the integer 123. The
    core schema is the rule, exactly, because it is YAML 1.2's default: what a YAML 1.2 reader of the same document gives, so the
    service's own tools read the document as haruspex does. A number is written as JSON writes one, without a leading zero or a
    `+`; `.inf` and `.nan`, which the core schema reads as floats, are refused, since JSON can't write them. A quoted or block value, or one tagged `!!str` or `!`, is a string.
  - A key is its text, as JSON's keys are, so `200:` is the status `"200"`.
  - Anchors and aliases are read, an alias written out where it stands.
  - Refused, each an error naming where (HAR3117): a key twice in one mapping, which YAML forbids and a reader might take either
    way; a tag other than the core schema's; a key that is a mapping or a sequence; more than one document in the file, or none;
    an alias inside the node its anchor names, which would write out for ever; an alias to no anchor; `.inf` and `.nan`, which
    JSON can't write; and aliases that write out to more than a million nodes.
  - The hash is of the YAML as read, as a JSON document's is of its own text.
- **The IR (0.42).** Each operation a call reads is recorded as an endpoint declaration with its `document`: the service's
  `url` and `openapi` as the config file names them. Its `schema` is the document (a URL as it is), its `pointer` the
  operation's responses (`/paths/~1plans~1{id}/get/responses`), and `files` the SHA-256 of every document and schema file it
  read, so a changed document is a change `check` reports. An operation nothing reads isn't recorded: a document may hold
  hundreds, of which the SQL calls a few. That loses nothing `check` needs, since each record carries every document's hash, and
  an operation the SQL starts to read is a new claim, which is a change too. Only a document that records an operation is
  labelled 0.42; the reader refuses an operation's `document` in a document labelled earlier, and a document labelled 0.42
  that records none.

**Amended** (24 Dec 2026). A fetch over `http` uses no proxy. The platform's client takes the proxy the environment or the system names, and
passes over it for this machine only where the environment says so (`NO_PROXY`), so with `HTTP_PROXY` set a document at `http://localhost`
was asked of the proxy: the URL left the machine, against the rule above, and the answer was the proxy's. A fetch over `https` still goes
through the proxy named, as other programs' do, since many networks have no other way out.

**Amended** (24 Dec 2026). A `$ref` in a local document that names a share or a device (`\\server\share\…`, `//server/share/…`) makes the
schema unknown, and is never looked for. On Windows, looking for a file on a share contacts its server and offers it the user's
credentials, so a document copied from elsewhere would choose a server, as a package would
([decision 0040](0040-a-dacpac-is-read-with-the-packages-of-its-database.md)). In a document fetched, `//host/plan.json` is a URL of the
same scheme, as before.

**Amended** (29 Dec 2026). An operation haruspex can't read is no longer left out where its path or its path item is at fault. It is unknown, and matched with every URL it may stand for, so
that a call of it isn't given another path's response ([decision 0278](0278-an-operation-that-can-t-be-read-answers-for-its-url.md)).

**Context.** A response was typed from a JSON Schema declared for each endpoint
([decision 0140](0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md)). Most services publish an OpenAPI document
instead, holding every operation's responses, so a team would write again for each endpoint what the document already says.

**Alternatives.**
- *Type an unlisted status as the union of those listed.* The document says nothing of it, and a gateway's error is not the
  service's, so that claims what nobody said. The validator would catch it at runtime, but a type that is wrong in the common
  case of a gateway's 401 is one a reader can't trust.
- *Read the document's `servers`.* A service is often called through a gateway at another URL, or at a deployment the document
  doesn't name; `url` is what the SQL sends, so it is what a call is matched against.
- *Prefer a path without names, as OpenAPI does.* The service routes the call; a gateway's rules or a service's own may not
  follow the document's, so a call two paths match claims neither.
- *Make the whole response unknown for any keyword not checked.* Leaving out an assertion that only refuses values gives a wider
  type, which no value the document allows breaks; an operation with `minimum: 0` in it would otherwise lose its type for no
  gain in soundness.
- *Keep a copy of a fetched document for a run without the network.* A copy may be stale without anyone knowing; a local file
  the person keeps is a copy they chose.

**Reason.** What a service sends is the service's, so only a declaration can say it; its OpenAPI document is that declaration,
written once by the service's owners. Reading it exactly, or not at all, keeps a declared response a claim of the document's,
never haruspex's guess, and the statuses it doesn't speak for stay unknown until someone does.

**In the code:** `OpenApiService`, `OpenApiSchemas`, `OpenApiDocuments` and `ConfigReader` in the config layer;
`DeclaredEndpoint.Unknown` and `DeclaredEndpoint.Operation`, `UrlTemplate`'s query after an operation's path, and
`IrInference`, which records the operations read, in Inference; `IrServiceDocument` and `IrEndpointDeclaration.Document` in the
IR; `YamlDocumentReader` in `Haruspex.Yaml`; `docs/configuration.md`, "Calls to REST services: `services`".
