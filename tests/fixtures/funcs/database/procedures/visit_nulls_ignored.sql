-- IGNORE NULLS and RESPECT NULLS. Member 1's minutes are 60, NULL, 45; member 2's are NULL throughout. FIRST_VALUE ignoring
-- NULLs is NULL only for member 2; LAG with a default ignoring NULLs is the default at a member's first visit, but NULL at member
-- 2's second, where the visit before is untimed; over a room, never NULL, it is never NULL. LAG at offset 0 ignoring NULLs reads
-- on to the visit before an untimed one. JSON_MODIFY writes the first timed minutes into a document, dropping the key where there
-- are none.
CREATE PROCEDURE gym.visit_nulls_ignored
AS
SELECT v.visit_id,
       FIRST_VALUE(v.minutes) IGNORE NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id) AS first_timed_minutes,
       LAST_VALUE(v.tip) RESPECT NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id) AS tip_so_far,
       LAG(v.minutes, 1, 0) IGNORE NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id) AS timed_minutes_before,
       LEAD(v.room, 1, 0) IGNORE NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id) AS next_room,
       LAG(v.minutes, 0) IGNORE NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id) AS minutes_or_last_timed,
       JSON_MODIFY(N'{"first_minutes":0}', N'$.first_minutes',
                   FIRST_VALUE(v.minutes) IGNORE NULLS OVER (PARTITION BY v.member_id ORDER BY v.visit_id)) AS summary
FROM gym.visit AS v
ORDER BY v.visit_id;
