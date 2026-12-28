CREATE VIEW silo.sale_by_weight
WITH SCHEMABINDING
AS
SELECT s.sale_id, s.invoice, s.tonnes
FROM silo.sale AS s;
GO
CREATE UNIQUE CLUSTERED INDEX cx_sale_by_weight ON silo.sale_by_weight (tonnes, sale_id);
