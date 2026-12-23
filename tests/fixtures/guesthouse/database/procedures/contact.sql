-- Two results whose rows have the same keys: under one an object, under the other JSON that nothing declares.
CREATE PROCEDURE inn.contact @short bit AS
IF @short = 1
    SELECT g.id, JSON_QUERY(JSON_OBJECT('phone': g.phone ABSENT ON NULL)) AS contact
    FROM inn.guest AS g
    ORDER BY g.id
    FOR JSON PATH;
ELSE
    SELECT g.id, JSON_QUERY(g.notes) AS contact
    FROM inn.guest AS g
    ORDER BY g.id
    FOR JSON PATH;
