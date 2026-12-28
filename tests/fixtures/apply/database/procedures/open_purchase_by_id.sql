-- A keyed view: its key is the table's. Read with NOEXPAND, which the indexed view allows, so by an index of the view's own,
-- which haruspex doesn't look for: a scan of one that isn't on the key can return a row twice, so nothing bounds the rows.
CREATE PROCEDURE mart.open_purchase_by_id
    @purchase_id int
AS
SET NOCOUNT ON;

SELECT o.purchase_id,
       o.placed_on,
       o.note
FROM mart.open_purchase AS o WITH (NOEXPAND)
WHERE o.purchase_id = @purchase_id;
