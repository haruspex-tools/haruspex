# Fixture: waybills

An invented carrier's database whose procedures take JSON parameters declared by a schema
([decision 0143](../../../docs/decisions/0143-a-parameter-s-json-may-be-declared.md)), each declaration allowing a value a read
certain to run fails on, or not, so that each HAR2107 warning
([decision 0183](../../../docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md)) and each case left
silent has a procedure. `ship.place_lines` is declared in the SQL, by `haruspex.jsonSchema` on the parameter; the rest in
`haruspex.json`. The schema files are in `schemas/`.

It is a project for the CLI, not deployed with the fixtures the differential tests share: a procedure that fails on a value its
declaration allows has no run to check, as a run is a call that returns. `DeclaredContradictionObservationTests` creates each
procedure on a server of its own, calls it with the value its warning names, under default options and again with `ANSI_WARNINGS`
and `ARITHABORT` off, and holds that the call fails; then calls it with the declaration's remedy applied and holds that it doesn't.
Three of its declarations also allow a number a `WITH` column rounds (HAR2108,
[decision 0192](../../../docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md)): `ship.weigh` and
`ship.register_parcel` (`1.0005` at `decimal(9,3)`) and `ship.price_parcel` (`1.00005` at `money`), each sent to its procedure by
`DeclaredRoundingObservationTests`.

| Procedure | What it shows |
|---|---|
| `ship.place_lines` | Two warnings at one read: each line's `sku` read strict and left optional, and `qty` converted to `int` and declared as anything |
| `ship.register_parcel` | A declaration that requires six keys, one a string of at least 16 characters: the value named fills each, the longest here (112 characters) |
| `ship.set_route` | A strict `JSON_VALUE` as the whole value of a `SET`, the key left optional |
| `ship.weigh` | A strict `WITH` column of a scalar type, where the declaration allows an object; and a `decimal` column, where it allows a number `JSON.stringify` writes with an exponent (`1e-7`) |
| `ship.list_stops` | A strict row path, where the declaration allows null |
| `ship.tag_parcel` | A strict `JSON_QUERY` as a `DECLARE`'s value: the key left optional, and a scalar allowed |
| `ship.find_parcel` | A `uniqueidentifier` column, where the declaration allows a number and any string |
| `ship.book_slot` | A `date` column, where the declaration allows any string |
| `ship.price_parcel` | A `money` column, where the declaration allows a boolean |
| `ship.count_boxes` | An `int` column under strings of at least three characters: the value is three letters, none of which converts |
| `ship.read_manifest` | A declaration whose top may be a string, which every JSON read fails on |
| `ship.first_depot` | A strict path from the top, where the declaration allows an array |
| `ship.dispatch` | A declared parameter passed whole to `ship.load_lines`, whose strict read is certain to run |
| `ship.maybe_route`, `ship.maybe_manifest`, `ship.top_line`, `ship.early_exit` | Silent: the read may not run, under `IF` (`ship.maybe_manifest` under `ship.read_manifest`'s declaration, whose top may be a string), after `TOP (1)`'s first row, or after a `RETURN` a value may reach |
| `ship.open_lines`, `ship.narrow_lines` | Silent: the declaration requires what the read does, or allows less (an integer within `int`'s range) |
| `ship.coded_lines`, `ship.patterned_lines`, `ship.dated_slot` | Silent: strings listed or of a pattern, at an `int` column, which haruspex can't say convert or not; strings of format date, at a `date` column, which do |
| `ship.reassigned` | Silent: the parameter is assigned before it is read |
| `ship.closed_route` | HAR2102 only: the declared object is closed and has no such key |
| `ship.line_count` | Silent: a function's parameter |
