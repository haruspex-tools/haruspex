-- UNPIVOT under FOR JSON PATH: every key is there, since neither the count nor the part is ever null.
CREATE PROCEDURE tally.part_counts_json
AS
SET NOCOUNT ON;

SELECT u.build_id, u.part, u.counted
FROM (SELECT b.build_id, b.wheels, b.saddles FROM tally.build AS b) AS b
UNPIVOT (counted FOR part IN (wheels, saddles)) AS u
ORDER BY u.build_id, u.part
FOR JSON PATH;
