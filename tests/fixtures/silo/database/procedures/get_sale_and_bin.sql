-- A join, though each table is looked up by a parameter: the indexed view may have the sale scanned.
CREATE PROCEDURE silo.get_sale_and_bin @invoice varchar(20), @bin_id int AS
SELECT s.sale_id, s.tonnes, b.label
FROM silo.sale AS s
CROSS JOIN silo.bin AS b
WHERE s.invoice = @invoice AND b.bin_id = @bin_id;
