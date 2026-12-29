-- SQL Server may read the function's body as a part of this query, and scan for the vessel there.
CREATE PROCEDURE ferry.get_crossing_load @crossing_id int AS
SELECT c.crossing_id, ferry.berths_of(c.call_sign) AS berths
FROM ferry.crossing AS c
WHERE c.crossing_id = @crossing_id;
