-- The queue-claim idiom through a join: a batch of open orders that have lines, claimed through a CTE over depot.pick_order
-- and depot.pick_line. The SET names pick_order's columns, so that is the table written: inserted is its row, typed as the
-- table declares it; deleted.qty, a column of pick_line, is not modelled; an order with two lines is returned once.
CREATE PROCEDURE depot.claim_lined_orders
    @batch int
AS
SET NOCOUNT ON;

WITH due AS
(
    SELECT TOP (@batch) o.order_id, o.status, o.note, l.qty
    FROM depot.pick_order AS o WITH (UPDLOCK, READPAST)
    INNER JOIN depot.pick_line AS l ON l.order_id = o.order_id
    WHERE o.status = 'open'
    ORDER BY o.placed_at, o.order_id
)
UPDATE due
SET status = 'picked'
OUTPUT inserted.order_id, inserted.status, inserted.note, deleted.qty;
