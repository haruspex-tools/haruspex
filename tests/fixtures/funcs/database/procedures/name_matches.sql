-- REGEXP_MATCHES' substring_matches (decision 0160): of a pattern with no group, one item, the match itself; of two groups, the
-- second optional, two items, null in all three keys where it takes no part, nested by FOR JSON; of a parameter, at least one
-- item, any of which may be null.
CREATE PROCEDURE gym.name_matches
    @pattern nvarchar(20)
AS
SELECT m.member_id, x.substring_matches AS letters
FROM gym.member AS m CROSS APPLY REGEXP_MATCHES(m.name, 'x') AS x
ORDER BY m.member_id, x.match_id;

SELECT m.member_id, x.substring_matches AS pairs
FROM gym.member AS m CROSS APPLY REGEXP_MATCHES(m.name, '([a-z])(x)?') AS x
ORDER BY m.member_id, x.match_id
FOR JSON PATH;

SELECT m.member_id, x.substring_matches AS found
FROM gym.member AS m CROSS APPLY REGEXP_MATCHES(m.name, @pattern) AS x
ORDER BY m.member_id, x.match_id;
