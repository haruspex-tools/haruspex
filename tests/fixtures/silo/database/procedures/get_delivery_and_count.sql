-- More than a plain lookup: the columnstore index may have it scanned.
CREATE PROCEDURE silo.get_delivery_and_count @ticket varchar(20) AS
SELECT d.delivery_id, d.tonnes, (SELECT COUNT(*) FROM silo.bin) AS bins
FROM silo.delivery AS d
WHERE d.ticket = @ticket;
