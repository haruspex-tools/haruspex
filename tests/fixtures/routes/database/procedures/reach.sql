-- Every stop, with how many stops it reaches in at most two crossings: none for a stop with no crossing out, through an outer
-- join over a CTE; and a row for the network itself, beside the stops.
CREATE PROCEDURE transit.reach
AS
WITH journey AS (
    SELECT p.stop_id, COUNT(f.stop_id) WITHIN GROUP (GRAPH PATH) AS crossings
    FROM transit.stop AS p, transit.crossing FOR PATH AS c, transit.stop FOR PATH AS f
    WHERE MATCH(SHORTEST_PATH(p(-(c)->f){1,2}))
)
SELECT s.name, j.crossings
FROM transit.stop AS s LEFT JOIN journey AS j ON j.stop_id = s.stop_id
UNION ALL
SELECT N'(network)', NULL;
