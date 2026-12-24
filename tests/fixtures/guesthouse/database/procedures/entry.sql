-- Two results whose rows hold a tuple of the same length, its second item an object of one key or of two.
CREATE PROCEDURE inn.entry @short bit AS
IF @short = 1
    SELECT g.id, JSON_ARRAY(1, JSON_OBJECT('phone': g.phone ABSENT ON NULL)) AS entry
    FROM inn.guest AS g
    ORDER BY g.id
    FOR JSON PATH;
ELSE
    SELECT g.id, JSON_ARRAY(1, JSON_OBJECT('phone': g.phone, 'guest': g.id ABSENT ON NULL)) AS entry
    FROM inn.guest AS g
    ORDER BY g.id
    FOR JSON PATH;
