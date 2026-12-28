-- The vessel is looked up by a column of the crossing, so SQL Server may scan for it.
CREATE PROCEDURE ferry.get_crossing @crossing_id int AS
SELECT c.crossing_id, c.departs, v.berths
FROM ferry.crossing AS c
JOIN ferry.vessel AS v ON v.call_sign = c.call_sign
WHERE c.crossing_id = @crossing_id;
