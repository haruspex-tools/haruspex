# Fixture: relays

An invented shop database that reads an invented REST service and a file of JSON lines through CLR functions, and declares the
JSON each returns ([decision 0151](../../../docs/decisions/0151-json-a-clr-function-returns-may-be-declared.md)): the
scalar function `rest.get_plan` in `haruspex.json`, under `functions`, and the table function `io.read_lines`'s column `payload`
in the SQL, by `haruspex.jsonSchema` on the column. The schema files are in `schemas/`.

It is a project for the CLI, not deployed with the fixtures the differential tests share: the functions' assembly isn't in the
repository, and their server has no assembly to call. `ClrJsonObservationTests` observes declared CLR JSON on a server of its
own, with an assembly compiled from source, and holds what haruspex infers of it to what the server returns.

| Procedure | What it shows |
|---|---|
| `shop.plans` | The declared value nested by `json_query` under `FOR JSON PATH`: the schema's object, its key left out when the call is NULL |
| `shop.plan_tiers` | A path into the declared value, typed by the schema's enum and nullable; the value itself, JSON text of the schema |
| `shop.stock` | A declared column read by `OPENJSON … WITH`, each column typed by the `WITH` clause: `sku` never null, since the schema requires it and `CROSS APPLY` reads no row where the payload is NULL, as for a declared table column; `qty` nullable, as a JSON number converted to `int` is |
| `shop.stock_lines` | The declared column nested under `FOR JSON AUTO`, where a CLR table function is no table, so its keys go in the request's object |
