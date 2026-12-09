-- Quiet: the declaration is narrower than the read: sku required, qty an integer within int's range.
CREATE PROCEDURE ship.narrow_lines @lines nvarchar(max) AS
SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty');
