# A number in a URL may be a fixed path's digits

**Date:** 30 Dec 2026

**Decision.** A call takes a declared response only where one declaration matches every URL the call may send, and no other declaration may match any of them. A number the SQL puts in the URL may be
written in any characters its type gives it, so it may be the digits another declaration's URL holds.

**Context.** A call that sends `/plans/` and an `int` was typed as `/plans/{id}` says, with `/plans/5` declared beside it. A call for plan 5 may get the other response. The same held between two
[`endpoints`](0140-a-rest-response-is-typed-from-a-schema-declared-for-its-endpoint.md) entries, between two operations of [an OpenAPI document](0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md),
and between one of each.

**How the two are asked.** `UrlTemplate.Matches` says that a declaration matches whatever the number is: the number lies whole inside a `{name}`. `UrlTemplate.MayMatch` says that it matches for some number: the
characters may also stand in the declaration's own text, or be shared between that and a name.

| Declared beside `/plans/{id}` | A call with | Result |
|---|---|---|
| `/plans/5`, `/plans/{id}5`, `/plans/-5` | an `int` | unknown |
| `/plans/1.0`, `/plans/{whole}.{part}` | a `decimal(9,1)` | unknown |
| `/plans/*` | an `int` in a `varchar(2)` that is never NULL | unknown |
| `/plans/new`, `/plans/2024-01`, `/plans/1.0` | an `int` | `/plans/{id}`'s |
| `/plans/-5` | a `tinyint` | `/plans/{id}`'s |

An `endpoints` entry speaks over an operation whose path can't be read ([decision 0278](0278-an-operation-that-can-t-be-read-answers-for-its-url.md)) only where it matches whatever the number is.

**What a number is written in** (`NumberText`, taken from the conversion; each form observed):

- An integer, a decimal, a `bit`, and `money` in style 2 or 126 are digits. A minus sign comes only first, and never from a `tinyint` or a `bit`. A point comes only from `money` or a decimal with a scale above 0.
- An `int`, `smallint` or `tinyint` that is too long for its `varchar` is written `*`. A `bigint`, a decimal or an `nvarchar` target fails instead.
- A `char` or an `nchar` is filled with spaces, which the URL then holds. So a URL with a number in one isn't known.
- A `float` or a `real` is rounded to six digits and may have an exponent (`1e+006`). `money` with no style is rounded to two places, and style 1 adds commas. `FORMAT` adds separators; `STR` adds spaces, or
  gives `****`. None of these is read as a number, so the URL isn't known. A decimal ignores a style, but one written with a style other than 0 isn't read either.

The same spaces follow a string in a longer `char`. `'{"tier":"' + CAST('x' AS char(3)) + '"}'` holds `x` and two spaces, and was typed as `"x"`. Text converted to a `char` it doesn't fill is no longer known text, in a
URL or in JSON.

**What it costs.** A call with such an overlap loses its type, and no setting gives it back, since the reply is one of two. Some lose it needlessly: `/plans/007`, or `/plans/12345` beside a `tinyint`, is no text the number
is ever written in, and is read as one it may be.

**Alternatives.**

- *Take the fixed path first, as OpenAPI says a server does.* It tells which response a known URL gets. Here the URL isn't known.
- *Type the call as either response.* It would be true, and would keep a type. It changes decision 0140's one declaration or none, and what the IR records, so it is a decision of its own.
- *Ask for each number whether the type can hold it.* It would keep the few types above. The matching would have to follow the value and not only its characters, for paths few documents have.

**In the code:** `NumberText`, `SentText`, `UrlTemplate` and `DeclaredEndpoints` in Inference; `Typer.ConvertedPieces` for the spaces.
