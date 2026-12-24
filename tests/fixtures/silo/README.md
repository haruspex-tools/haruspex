# Fixture: silo

An invented grain store, for the tables that SQL Server may scan for a key though no hint asks it to: one with a columnstore index and one that an indexed view reads, beside one with neither
([decision 0242](../../../docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md)). What the server does over each is observed in `GuaranteeObservationTests.Scans.cs`. No part of it comes from a real system.

| Procedure | Covers |
|---|---|
| `silo.get_bin` | an ordinary table, with a subquery beside the lookup: at most one row |
| `silo.get_delivery` | a plain lookup of the table with a columnstore index: at most one row |
| `silo.get_delivery_and_count` | the same with a subquery over another table: any number of rows, and HAR2112 |
| `silo.get_delivery_by_id` | that subquery beside a lookup by the clustered key: at most one row |
| `silo.get_sale` | a plain lookup of the table an indexed view reads: at most one row |
| `silo.get_sale_and_bin` | the same joined to another table, each by a parameter: any number of rows, and HAR2112 |
| `silo.get_first_sale_and_bin` | the same with `TOP (1)`: at most one row |
