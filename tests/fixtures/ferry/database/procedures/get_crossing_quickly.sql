-- Rows read uncommitted may come twice in ways of their own, which the setting says nothing of.
CREATE PROCEDURE ferry.get_crossing_quickly @crossing_id int AS
SELECT c.crossing_id, c.departs, v.berths
FROM ferry.crossing AS c
JOIN ferry.vessel AS v WITH (NOLOCK) ON v.call_sign = c.call_sign
WHERE c.crossing_id = @crossing_id;
