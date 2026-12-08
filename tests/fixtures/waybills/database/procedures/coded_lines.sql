-- Quiet: qty is one of two strings; which strings an int column converts isn't modelled.
CREATE PROCEDURE ship.coded_lines @lines nvarchar(max) AS
SELECT qty FROM OPENJSON(@lines) WITH (qty int '$.qty');
