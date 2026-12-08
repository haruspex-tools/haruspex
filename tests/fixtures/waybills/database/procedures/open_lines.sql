-- Quiet: the declared object is open, and a key the procedure doesn't read is lost, never a failure.
CREATE PROCEDURE ship.open_lines @lines nvarchar(max) AS
SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
