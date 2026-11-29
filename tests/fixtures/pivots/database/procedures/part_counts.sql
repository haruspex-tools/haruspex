-- UNPIVOT straight from a table: a row for each part counted, none for a NULL, so the count is never null. The part is named
-- as the table declares its column.
CREATE PROCEDURE tally.part_counts
AS
SET NOCOUNT ON;

SELECT u.build_id, u.part, u.counted
FROM tally.build AS b
UNPIVOT (counted FOR part IN (wheels, frames, saddles)) AS u
ORDER BY u.build_id, u.part;
