# Fixture: crates

An invented packing service whose procedures take their input as JSON text in an `nvarchar(max)` parameter and read it with
`OPENJSON … WITH`, `JSON_VALUE` and `JSON_QUERY`. Each parameter's JSON is inferred from those reads
([decision 0181](../../../docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md)), or, where a use
stops inference, stays a string with a note that says why.

The seed is two items, one at the full length of its `sku` and `title`. What the procedures return comes mostly from the
JSON each run sends, so the runs carry the edges: a `smallint` at both its bounds, a `bigint` past 2^53 as its digits, a
`decimal(9, 2)` at both its bounds, a UTF-8 `varchar(10)` at ten bytes of two-byte characters, and null where a key is lax.

| Procedure | Covers |
|---|---|
| `crate.place_lines` | `INSERT … SELECT … FROM OPENJSON(@lines) WITH (…)`, certain to run over every row: an object or an array of closed objects, or the empty object, from which `OPENJSON` reads no row; `sku` required by its strict path, `qty` lax, `packing` kept whole `AS JSON` |
| `crate.first_line` | the same strict read under `TOP (1)`, which stops at the first row: nothing is required, and an item may be null |
| `crate.set_mode` | `JSON_VALUE(@options, 'strict $.mode')` and `JSON_QUERY(@options, '$.limits')` as variables' initial values, certain to run: an object only, `mode` a required scalar, `limits` an optional object or array |
| `crate.read_totals` | `bigint`, `decimal`, `bit`, `date` and `uniqueidentifier` columns, each converting its value from the JSON text: what each keeps |
| `crate.label_crate` | a `varchar(10)` column under a UTF-8 collation, which counts bytes where the schema counts characters |
| `crate.tag_crate` | columns too short for some numbers and booleans, which arrive as their text: `varchar(3)` takes a number of three characters and no boolean, `varchar(4)` takes `true`, `varchar(5)` takes both, and `varchar(25)` every number |
| `crate.mark_crate` | keys read as text of a few characters, and as another type only where a flag says so: each takes the number or the boolean that either read keeps, an `int`'s beside `varchar(3)`, neither boolean beside a `uniqueidentifier`, both beside a `bit`, and anything beside `JSON_VALUE` |
| `crate.check_manifest` | `ISJSON(@manifest)`, a use other than a read, which lets text that isn't JSON through: the parameter stays a string |
| `crate.first_sku` | a path with an index step, which isn't read: the parameter stays a string |
| `crate.place_order` | the order passed whole to `crate.place_lines` by a call certain to run: it takes what `place_lines` reads, `sku` required |
| `crate.maybe_place` | the same call in an `IF`, which may not run: the keys are taken, none required |
| `crate.try_place` | the same call in `TRY`, whose `CATCH` takes a missing `sku`: none required |
| `crate.count_lines` | the scalar function `crate.line_count` as the whole select list, its strict read in its last `RETURN`: `sku` required |
| `crate.list_lines` | the inline function `crate.lines_of` as the only source, whose own query reads every row: `sku` required |
| `crate.list_packed` | the multi-statement function `crate.packed` read under a `WHERE`, so not claimed certain: none required |
| `crate.restamp` | the options passed as `OUTPUT` to `crate.stamp`, which may replace them: the parameter stays a string |
| `crate.label_note` | an `nvarchar` note passed to `crate.note_label`'s `varchar` one, which replaces characters outside its code page: the parameter stays a string |
| `crate.ping`, `crate.pong` | each passes the document to the other, a cycle, which isn't followed: each stays a string |
| `crate.place_later` | a call of a procedure the project doesn't have, so every call fails (2812): the parameter stays a string |

The functions `crate.line_count`, `crate.lines_of` and `crate.packed`, and the procedures `crate.stamp` and
`crate.note_label`, are there to be called; a function's parameters are inferred only for its callers.
