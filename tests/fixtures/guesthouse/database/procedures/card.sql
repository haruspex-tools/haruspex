-- An object with a key that may be absent, or one declared to allow keys it doesn't list.
CREATE PROCEDURE inn.card @short bit AS
SELECT
    g.id,
    JSON_QUERY(CASE WHEN @short = 1 THEN JSON_OBJECT('phone': g.phone ABSENT ON NULL) ELSE g.prefs END) AS card
FROM inn.guest AS g
ORDER BY g.id
FOR JSON PATH;
