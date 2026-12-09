-- Every stop reachable from one, by the fewest crossings: the stops passed through, how many crossings and minutes, where the
-- journey ends and the dearest toll on the way.
CREATE PROCEDURE transit.journeys @from int
AS
SELECT p.name AS origin,
       STRING_AGG(f.name, N' > ') WITHIN GROUP (GRAPH PATH) AS via,
       COUNT(f.stop_id) WITHIN GROUP (GRAPH PATH) AS crossings,
       COUNT_BIG(c.note) WITHIN GROUP (GRAPH PATH) AS notes,
       SUM(c.minutes) WITHIN GROUP (GRAPH PATH) AS minutes,
       LAST_VALUE(f.name) WITHIN GROUP (GRAPH PATH) AS destination,
       LAST_VALUE(f.kiosk) WITHIN GROUP (GRAPH PATH) AS kiosk,
       MAX(c.toll) WITHIN GROUP (GRAPH PATH) AS dearest_toll
FROM transit.stop AS p, transit.crossing FOR PATH AS c, transit.stop FOR PATH AS f
WHERE MATCH(SHORTEST_PATH(p(-(c)->f)+)) AND p.stop_id = @from;
