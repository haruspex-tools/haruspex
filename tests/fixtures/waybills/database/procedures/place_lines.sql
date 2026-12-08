-- Two warnings at one read: the declaration leaves sku optional and allows any qty, and every call reads each line's sku strict and
-- converts its qty to int. Declared in the SQL, below; every other procedure is declared in haruspex.json.
CREATE PROCEDURE ship.place_lines @lines nvarchar(max) AS
SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty');
GO
EXECUTE sp_addextendedproperty @name = N'haruspex.jsonSchema', @value = N'schemas/lines.schema.json', @level0type = N'SCHEMA', @level0name = N'ship', @level1type = N'PROCEDURE', @level1name = N'place_lines', @level2type = N'PARAMETER', @level2name = N'@lines';
