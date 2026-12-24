# Fixture: scales

An invented weighbridge's database whose procedures take JSON parameters declared by a schema
([decision 0143](../../../docs/decisions/0143-a-parameter-s-json-may-be-declared.md)), and whose config file declares that its callers
set `ANSI_WARNINGS` on ([decision 0038](../../../docs/decisions/0038-the-callers-session-is-declared.md)). Under that session a number
past a column's range fails the call, so a declaration that allows one is warned of (HAR2107,
[decision 0183](../../../docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md), as amended on 9 Dec 2026); with
nothing declared, as in `waybills`, it is silent, as a caller with both options off gets NULL or a value read before, and the call
goes on. A number past a column's scale, which the column never holds, whatever the session, is warned of too (HAR2108,
[decision 0192](../../../docs/decisions/0192-a-declared-number-a-read-changes-is-warned-of.md)), on `yard.weigh_load` (`1.005`),
`yard.charge_fee` (`1.00005`), `yard.read_gauge` (`0.1`, which a `real` can't hold) and `yard.count_axles`; and
`DeclaredRoundingObservationTests` sends each to its procedure under each of the eight combinations of `ANSI_WARNINGS`,
`ARITHABORT` and `NUMERIC_ROUNDABORT`, and holds that the column never gives it.

It is a project for the CLI, not deployed with the fixtures the differential tests share. `DeclaredRangeObservationTests` creates each
procedure on a server of its own, calls it with the value its warning names under each session the declaration allows
(`ANSI_WARNINGS` on, `ARITHABORT` on or off), and holds that the call fails; with both off, that it doesn't; and with the remedy in
the SQL applied, that it doesn't under any.

| Procedure | What it shows |
|---|---|
| `yard.count_pallets` | A `tinyint` column under any integer: `256` |
| `yard.weigh_load` | A `decimal(5,2)` column under any number from 0: `999.995`, which rounds to `1000.00` |
| `yard.charge_fee` | A `smallmoney` column under a number from 0 to 1000000: `214748.36475`, which rounds past its greatest |
| `yard.read_gauge` | A `real` column under any number: `3.4028236e38` |
| `yard.count_bays` | Silent: an integer from 0 and below 256 (`exclusiveMaximum`), which is `tinyint`'s range |
| `yard.log_drift` | Silent: a `float` column, past whose range no number a double holds is, and which holds every number a caller sends |
| `yard.count_axles` | A `decimal(5,0)` column under a number from 1 to 99999: `1.5`, which it rounds to 2 (HAR2108); no range warning, as the declaration's range is inside the column's |
| `yard.price_ticket` | Silent: a `decimal(9,2)` column under a `multipleOf` of 0.01 within its range, every number of which it holds |
| `yard.log_tare` | Silent: a `float` column read from a `json` parameter, whose text the generated function checks for a number the `json` type would change or refuse ([decision 0195](../../../docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md)) |
