-- An index step is a path not read: @lines stays a string.
CREATE PROCEDURE crate.first_sku @lines nvarchar(max)
AS
SELECT JSON_VALUE(@lines, '$[0].sku') AS sku;
