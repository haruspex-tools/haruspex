-- The same with TOP (1), which stops at the first copy of the row.
CREATE PROCEDURE silo.get_first_sale_and_bin @invoice varchar(20), @bin_id int AS
SELECT TOP (1) s.sale_id, s.tonnes, b.label
FROM silo.sale AS s
CROSS JOIN silo.bin AS b
WHERE s.invoice = @invoice AND b.bin_id = @bin_id;
