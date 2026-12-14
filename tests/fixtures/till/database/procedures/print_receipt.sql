-- An xml OUTPUT parameter with a default, which the mssql driver can't receive, beside one it can.
CREATE PROCEDURE till.print_receipt
    @product_id int,
    @receipt xml = NULL OUTPUT,
    @copies int OUTPUT
AS
SET @receipt = (SELECT p.sku FROM till.product AS p WHERE p.product_id = @product_id FOR XML PATH('line'), TYPE);
SET @copies = 2;
SELECT p.name, p.price FROM till.product AS p WHERE p.product_id = @product_id;
