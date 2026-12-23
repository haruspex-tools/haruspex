-- An object whose one key, best, is also the name of a room in the map it stands beside.
CREATE PROCEDURE inn.best_room @short bit AS
SELECT
    g.id,
    JSON_QUERY(CASE
        WHEN @short = 1 THEN JSON_OBJECT('best': JSON_OBJECT('phone': g.phone ABSENT ON NULL))
        ELSE (SELECT JSON_OBJECTAGG(s.room : JSON_OBJECT('nights': s.nights ABSENT ON NULL)) FROM inn.stay AS s WHERE s.guest_id = g.id)
    END) AS rooms
FROM inn.guest AS g
ORDER BY g.id
FOR JSON PATH;
