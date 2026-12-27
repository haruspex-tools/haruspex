-- A plain lookup, which was only ever seen to seek.
CREATE PROCEDURE silo.get_delivery @ticket varchar(20) AS
SELECT d.delivery_id, d.tonnes
FROM silo.delivery AS d
WHERE d.ticket = @ticket;
