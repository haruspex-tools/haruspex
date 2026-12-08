-- The inline function is the query's only source: its rows are read, and sku is required.
CREATE PROCEDURE crate.list_lines @lines nvarchar(max)
AS
SELECT sku, qty FROM crate.lines_of(@lines);
