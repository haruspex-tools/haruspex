# Fixture: ferry

An invented ferry line, whose config file declares `"assume": { "scansFindEachKeyOnce": true }`
([decision 0245](../../../docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md)): each lookup that a scan may repeat is one row at most again, but the one that reads
with `NOLOCK`. The IR names the setting, and each file's header says it. No part of it comes from a real system.

| Procedure | Covers |
|---|---|
| `ferry.get_crossing` | a join by a key compared with a column of another table: at most one row |
| `ferry.get_crossing_load` | a call of a scalar function that looks a row up by the column it is given: at most one row |
| `ferry.get_crossing_quickly` | the same join with `NOLOCK` on the table looked up: any number of rows, whatever is assumed |

It is a project, so that its config file is read as the command reads it, and it isn't deployed. What the server does in each lookup is observed in
`GuaranteeObservationTests`.
