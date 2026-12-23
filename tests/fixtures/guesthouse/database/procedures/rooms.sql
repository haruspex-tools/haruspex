-- Two maps by room, whose values are objects of one key or of two.
CREATE PROCEDURE inn.rooms @short bit AS
SELECT
    g.id,
    JSON_QUERY(CASE
        WHEN @short = 1 THEN (SELECT JSON_OBJECTAGG(s.room : JSON_OBJECT('comment': s.comment ABSENT ON NULL)) FROM inn.stay AS s WHERE s.guest_id = g.id)
        ELSE (SELECT JSON_OBJECTAGG(s.room : JSON_OBJECT('nights': s.nights, 'comment': s.comment ABSENT ON NULL)) FROM inn.stay AS s WHERE s.guest_id = g.id)
    END) AS rooms
FROM inn.guest AS g
ORDER BY g.id
FOR JSON PATH;
