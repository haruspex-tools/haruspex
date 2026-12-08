-- Quiet: TOP (1) stops OPENJSON after the first row, so a later line without its sku is never read.
CREATE PROCEDURE ship.top_line @lines nvarchar(max) AS
SELECT TOP (1) sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
