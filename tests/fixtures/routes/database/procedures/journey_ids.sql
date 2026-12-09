-- The stop each journey ends at and its last crossing, as ids, with the fares on the way: as rows, and as JSON.
CREATE PROCEDURE transit.journey_ids @from int
AS
SELECT LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH) AS reached,
       LAST_VALUE(c.$edge_id) WITHIN GROUP (GRAPH PATH) AS last_crossing,
       MIN(f.fare) WITHIN GROUP (GRAPH PATH) AS cheapest_fare,
       AVG(f.fare) WITHIN GROUP (GRAPH PATH) AS mean_fare
FROM transit.stop AS p, transit.crossing FOR PATH AS c, transit.stop FOR PATH AS f
WHERE MATCH(SHORTEST_PATH(p(-(c)->f)+)) AND p.stop_id = @from;

SELECT LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH) AS reached,
       STRING_AGG(f.name, N', ') WITHIN GROUP (GRAPH PATH) AS via
FROM transit.stop AS p, transit.crossing FOR PATH AS c, transit.stop FOR PATH AS f
WHERE MATCH(SHORTEST_PATH(p(-(c)->f)+)) AND p.stop_id = @from
FOR JSON PATH;
