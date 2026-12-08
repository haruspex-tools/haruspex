-- The multi-statement function is read under a WHERE, so the call isn't claimed certain: its keys are taken, none required.
CREATE PROCEDURE crate.list_packed @lines nvarchar(max)
AS
SELECT sku, packing FROM crate.packed(@lines) WHERE sku <> '';
