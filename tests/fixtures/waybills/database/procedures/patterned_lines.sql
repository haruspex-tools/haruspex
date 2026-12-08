-- Quiet: qty is a string of a pattern, which haruspex can't say whether a letter matches.
CREATE PROCEDURE ship.patterned_lines @lines nvarchar(max) AS
SELECT qty FROM OPENJSON(@lines) WITH (qty int '$.qty');
