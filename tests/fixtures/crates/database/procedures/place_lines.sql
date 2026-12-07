-- Every row's sku is read strict, and the INSERT … SELECT reads every row: each line must have one. qty is lax, and packing
-- is kept whole AS JSON.
CREATE PROCEDURE crate.place_lines @lines nvarchar(max)
AS
SET NOCOUNT ON;
DECLARE @kept TABLE (sku varchar(20) NOT NULL, qty smallint NULL, packing nvarchar(max) NULL);
INSERT @kept (sku, qty, packing)
SELECT sku, qty, packing
FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty smallint '$.qty', packing nvarchar(max) '$.packing' AS JSON);
SELECT k.sku, k.qty, k.packing, i.title
FROM @kept AS k
LEFT JOIN crate.item AS i ON i.sku = k.sku;
