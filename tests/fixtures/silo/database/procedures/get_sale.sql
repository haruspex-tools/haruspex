-- A plain lookup of a table that an indexed view reads.
CREATE PROCEDURE silo.get_sale @invoice varchar(20) AS
SELECT s.sale_id, s.tonnes
FROM silo.sale AS s
WHERE s.invoice = @invoice;
