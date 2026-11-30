-- UNPIVOT of two strings of one type through a derived table whose select list names them in its own case, then a PIVOT of
-- the result back, and an UNPIVOT after an UNPIVOT.
CREATE PROCEDURE tally.finishes
AS
SET NOCOUNT ON;

SELECT u.build_id, u.finish, u.colour
FROM (SELECT b.build_id, b.paint AS Paint, b.tape AS Tape FROM tally.build AS b) AS b
UNPIVOT (colour FOR finish IN (paint, tape)) AS u
ORDER BY u.build_id, u.finish;

SELECT p.build_id, p.Paint, p.Tape
FROM (SELECT b.build_id, b.paint AS Paint, b.tape AS Tape FROM tally.build AS b) AS b
UNPIVOT (colour FOR finish IN (paint, tape)) AS u
PIVOT (MAX(colour) FOR finish IN ([Paint], [Tape])) AS p
ORDER BY p.build_id;

SELECT v.build_id, v.part, v.slot, v.n
FROM (SELECT b.build_id, b.wheels, b.frames, b.saddles FROM tally.build AS b) AS b
UNPIVOT (counted FOR part IN (wheels, frames)) AS u
UNPIVOT (n FOR slot IN (saddles, counted)) AS v
ORDER BY v.build_id, v.part, v.slot;
