# An unnamed column is typed in its place

**Date:** 30 Nov 2026. The maintainer chose this (option (d) of four) on 30 Nov 2026, and IR 0.44 was decided the
same day.

**Decision.** A result column without a name is typed in its place, as any column is. The IR holds it as SQL Server sends it: a
field marked `"unnamed": true`, with no name, in its position in the row (IR 0.44). How a reader that keys a row by column name
receives it is that reader's convention, which the IR's library states once (`IrKeyedRow`) and the Zod, JSON Schema and mssql
emitters follow. A warning (HAR2106) names each such column by its place and expression, so that the SQL can name it.

**What SQL Server does** (observed on SQL Server 2025 RTM-CU10, `UnnamedColumnObservationTests`). It sends such a column with an
empty name, and `sp_describe_first_result_set` describes it with none, in its place. `INSERT … EXEC` takes it by position, so
no name is needed there. Where a name is needed, it refuses the query: `FOR JSON` (13605), a derived table or a CTE (8155), a
view (4511) and `SELECT … INTO` (1038), unless a column list names it. A `UNION` takes its first query's names, so a later
query's alias names nothing. No column may be named `""`: an empty alias is refused (1038).

**What the mssql driver does** (12.7.14, `lib/tedious/request.js`, and its other back end alike; observed in
`MssqlDriverObservationTests.UnnamedColumns.cs`), called through `execute()`, as the generated functions call it. It keys a row by column name, so every unnamed column lands on the key `""`. A
column whose key already holds a value that is neither null nor undefined joins it in an array; otherwise it takes the key,
overwriting a null. So:

- one unnamed column is the value of `""`, null included, and the key is always there;
- several are an array of every one, in order, each NULL kept, once a value has arrived; when the first is never NULL, that is
  always all of them;
- when the first may be NULL, a NULL before the first value is lost: `""` holds a value in one row and an array of fewer in
  another, and which column a value came from can't be told.

On the driver's default back end, tedious, `query()` and `batch()` differ in one way: they keep a NULL before the first value, so
several are always an array of every one. On its other back end they drop it as `execute()` does (both read in the
source of version 12.7.14, and held by no test). The types below hold under either rule.

`recordset.columns` is keyed by name too, so it describes only the last unnamed column. SqlClient (7.1.1) reads each column as
`""`, and `GetOrdinal("")` gives the first; what a mapper by name makes of them is its own choice, which haruspex doesn't model.

**So the generated schemas** have one key `""` for a row's unnamed columns, in the place of the first: the column's own type
for one; a tuple of each, in order, for several whose first is proved never null; and `z.unknown()`, saying why and to alias the
columns, for several whose first may be null. A union of the shapes the driver may give is sound, but a caller can't tell which
column a value came from, so it isn't claimed. Every named column is typed as ever.

**Elsewhere.** `INSERT … EXEC` of such a procedure types the table's columns by position, which it couldn't while the result was
unknown. `IrComparison` matches an unnamed column by its place (`[#2]`, counting every column from one, as `column_ordinal`
does), and reports an alias given or taken away as `IrChangeKind.ColumnNamed`. Combining two databases pairs their unnamed columns in order;
those only one has may be left out. A union's rows meet the other database's rows of as many unnamed columns, or of none, so a
procedure whose branches return different numbers of them meets its own branches; rows that could meet only rows with another
number of them are unbridgeable, since the driver's `""` is a value for one and an array for two. Fitting an application to a database compares rows as the application reads them, by `""`. `haruspex explain`
takes `[#2]` for one column and `[""]` for the key.

**A config file can't override an unnamed column.** An override that addresses one, by `[#2]` or `[""]`, is refused, saying to
alias the column: the fix belongs in the SQL, where it names the column for every reader, and the config file's paths are a
user-facing syntax not to be widened in passing.

**Alternatives.** (a) Keep the result unknown, naming the column: sound, but it hides every other column of 65 results in the
public corpora. (b) Type the result as the driver presents it, with a field named `""` in the IR: refused, because it puts a
driver-only concept into the document, which other readers (SqlClient by ordinal, a JSON Schema user with another driver) would
have to undo, and can't once several columns are folded into one. (c) Type the named columns and leave the unnamed ones out:
sound with stripping objects, but not with `"objects": "strict"`, which refuses the `""` key every row has, so `""` has to be
declared anyway, which is (d) without typing it. Reading such a result with the driver's `arrayRowMode` would need a name
invented for each column, which no one wrote.

**Not decided here.** Two columns of one name are folded by the same rule, NULL-dropping included, so `duplicate-column` is
right to keep them unknown; the Inference README's "an array of both" understates it.
