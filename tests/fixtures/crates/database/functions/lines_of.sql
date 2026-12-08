-- An inline function whose query reads every row: sku is required wherever its rows are read.
CREATE FUNCTION crate.lines_of (@lines nvarchar(max))
RETURNS TABLE
AS
RETURN SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty smallint '$.qty');
