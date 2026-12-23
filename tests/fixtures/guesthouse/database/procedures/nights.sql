-- An object with a key that may be absent, or a map whose keys are the rooms.
CREATE PROCEDURE inn.nights @short bit AS
SELECT
    g.id,
    JSON_QUERY(CASE
        WHEN @short = 1 THEN JSON_OBJECT('total': (SELECT SUM(s.nights) FROM inn.stay AS s WHERE s.guest_id = g.id) ABSENT ON NULL)
        ELSE (SELECT JSON_OBJECTAGG(s.room : s.nights) FROM inn.stay AS s WHERE s.guest_id = g.id)
    END) AS nights
FROM inn.guest AS g
ORDER BY g.id
FOR JSON PATH;
