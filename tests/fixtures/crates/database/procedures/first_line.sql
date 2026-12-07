-- The strict read of sku stops at the first row, so a later line may lack one: nothing is required.
CREATE PROCEDURE crate.first_line @lines nvarchar(max)
AS
SELECT TOP (1) sku
FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
