# The null rule `proposed-row`

A null rule, `IrNullRule.ProposedRow` in the IR's model. A value may be null because it is of a row a statement proposed and the table never stored.

## What it means

The procedure writes to a table with an `INSTEAD OF` trigger, and reads `inserted` through `OUTPUT … INTO`. SQL Server runs the trigger in
place of the write, so `inserted` holds the row as the statement proposed it. Nothing has checked it against the table: a `NOT NULL`
column may be null, a `CHECK` may not hold, an identity is 0 and a `rowversion` is null.

```sql
CREATE TRIGGER sales.orders_held ON sales.orders INSTEAD OF INSERT AS
    INSERT sales.held_orders (customer_id) SELECT i.customer_id FROM inserted AS i;
```

Here `INSERT sales.orders (customer_id) OUTPUT inserted.order_id INTO @ids VALUES (@customer)` puts 0 in `@ids`, not the order's
number.

## What to do about it

Nothing in the config file removes it, since the value can be null. `COALESCE` of the column itself does,
`COALESCE(inserted.quantity, 0)`. `ISNULL(inserted.quantity, 0)` doesn't: SQL Server drops an `ISNULL` over a column declared `NOT NULL`,
so it still gives `NULL`, inside a `COALESCE` too. To return the row the table holds, read it from the table after the
write, or have the trigger's own code store it where the procedure can read it.

## What it rests on

Observed against SQL Server in `Output_into_gives_the_row_proposed_under_an_instead_of_trigger` (`DmlObservationTests`). Why:
[decision 0246](../decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md).

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
