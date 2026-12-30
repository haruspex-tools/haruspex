# An operation that can't be read answers for its URL

**Date:** 29 Dec 2026

**Decision.** An operation that a service's OpenAPI document declares, or may declare, and that haruspex can't read is kept, matched with every URL it may stand for, and
unknown. It is never left out.

**Context.** A call takes the response of the one operation it matches ([decision 0156](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)), so an
operation left out changes what a call of it is given. With `GET /plans/{id}` in the document beside a `/plans/new` that haruspex dropped, a call of `/plans/new` had one match,
and was typed as a plan. A document's reader is then told what nobody said.

**What is kept.**

- **A path's item, and each one its `$ref`s lead to.** OpenAPI lets an item hold a `$ref` and operations beside it, and the item named may hold a `$ref` of its own. The operations of all of them
  are read, each in its own document. OpenAPI leaves it undefined which holds where two of them give the same method, so that operation is unknown. `servers` in any of them makes every
  operation of the path unknown.
- **An item that can't be read** may have any operation, so all five methods haruspex reads are unknown: one that is no object, whose `$ref` leads to nothing or back to itself, or that gives no
  operation at all. OpenAPI lets an item be empty where the reader isn't allowed to see its operations.
- **A method whose value is no operation**, or whose name isn't in lower case (`GET`) beside one that is, is unknown alone.
- **A path that isn't one OpenAPI gives** is matched with what it may stand for (`UrlTemplate.Any`):

| The path | Matches |
|---|---|
| two names side by side, `/plans/{year}{month}` | the path with one name there |
| a query or a fragment, `/plans?all=1` | the path before it, with any query or fragment, or none |
| no `/` at its start, `plans` | the path with one |
| a `{` without its `}`, `/plans/{id`, or a name that holds `/`, `?` or `#`, `/plans/{id?}` | what comes before the `{`, then anything |
| a `}` without its `{`, `/plans/id}` | what comes before the name it may end, then anything: up to the last `/` before the `}`, or to the end of the last whole name if that is later |
| `$ref` among the paths, a whole URL, or a `.` or `..` segment, `/old/../plans` | every URL of the service |

Where what comes before is a path and a `/`, the path without the `/` is matched too. `paths` has no `$ref` in OpenAPI, but a document that is to be put together from several files may be written with one.

A number the SQL puts in the URL may be the digits such a path holds, or any other ([decision 0286](0286-a-number-in-a-url-may-be-a-fixed-path-s-digits.md)).

**An endpoint the config file declares** speaks for every URL it matches over an operation whose path can't be read (`endpoints`). It is the way to give a type to a call that such a path
would leave unknown. Over an operation whose path can be read, the rule is decision 0156's: the endpoint takes the place of the operation of its own URL, and any other overlap is unknown.

**A response** is followed through each `$ref` to the end. One whose `content` is no object is unknown, and is never read as a response without content, which `unlisted` would speak for.

**A name is one segment, whatever it is called.** Some gateways write `/plans/{proxy+}` in the documents they export for any path from there on. It is read as OpenAPI defines a path
parameter, as one segment. So where a gateway means more by it, a call of `/plans/7/lines` matches nothing and is unknown, but a call of `/plans/7` beside `/plans/{id}` and `/{proxy+}` is typed as
`/plans/{id}` says, since `/{proxy+}` stands for one segment. Other ways to write a route, such as `/plans/*` and `/plans/:id`, are no names in OpenAPI and are read as written.

**Alternatives.**

- *Refuse the document.* It is the service's, and most of its operations may be read. An error would stop every run for one path the SQL may never call.
- *Leave the operation out and warn.* The type would still be wrong, and a warning in a long run may be missed.
- *Match each path that can't be read with every URL of the service.* It would be sound, and one bad path would leave every call unknown. It is done only where the path says nothing of which it is.
- *Read `{proxy+}` as the gateways that write it do.* OpenAPI has no such form. Every call of that method under it would be unknown, in a document where most paths are precise.

**In the code:** `OpenApiService.PathItems`, `OpenApiService.PathProblem` and `EndpointDeclaration.PathUnread` in the config layer; `UrlTemplate.Any`, `UrlTemplate.Under` and `DeclaredEndpoints` in Inference.
