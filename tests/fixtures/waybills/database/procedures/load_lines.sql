-- What ship.dispatch passes its order to: undeclared, so its reads are taken by the caller.
CREATE PROCEDURE ship.load_lines @lines nvarchar(max) AS
SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
