-- The clustered key, whose index is the table.
CREATE PROCEDURE silo.get_delivery_by_id @delivery_id int AS
SELECT d.ticket, d.tonnes, (SELECT COUNT(*) FROM silo.bin) AS bins
FROM silo.delivery AS d
WHERE d.delivery_id = @delivery_id;
