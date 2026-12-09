# Fixture: scales

An invented weighbridge's database whose procedures take JSON parameters declared by a schema
([decision 0143](../../../docs/decisions/0143-a-parameter-s-json-may-be-declared.md)), and whose config file declares that its callers
set `ANSI_WARNINGS` on ([decision 0038](../../../docs/decisions/0038-the-callers-session-is-declared.md)). Under that session a number
past a column's range fails the call, so a declaration that allows one is warned of (HAR2107,
[decision 0183](../../../docs/decisions/0183-a-declared-parameter-the-procedure-refuses-is-warned-of.md), as amended for 6n-e); with
nothing declared, as in `waybills`, it is silent, as a caller with both options off gets NULL or a value read before, and the call
goes on.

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
| `yard.log_drift` | Silent: a `float` column, past whose range no number a double holds is |
