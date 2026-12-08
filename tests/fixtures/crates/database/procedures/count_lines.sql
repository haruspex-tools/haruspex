-- The scalar function's value is the whole select list, so the call runs: sku is required.
CREATE PROCEDURE crate.count_lines @lines nvarchar(max)
AS
SELECT crate.line_count(@lines) AS lines;
