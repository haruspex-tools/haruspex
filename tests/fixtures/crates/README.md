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
| `crate.check_manifest` | `ISJSON(@manifest)`, a use other than a read, which lets text that isn't JSON through: the parameter stays a string |
| `crate.first_sku` | a path with an index step, which isn't read: the parameter stays a string |
