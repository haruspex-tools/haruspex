-- Query maker, seed 1814, reduced by hand.
-- claim: crash: InvalidOperationException in BuiltInType.RanksAtLeast
-- status: fixed
-- session: declared
-- reason: haruspex ranks the types of a COALESCE's arguments, and json has no rank there; a window function brings it to do so with no comparison
-- server: creates it, and returns no rows
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al1 int NOT NULL,
    al2 json NOT NULL,
    al3 date NULL
);
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT COALESCE(CASE WHEN t1.al3 IS NULL THEN LAST_VALUE(t1.al2) OVER (ORDER BY t1.al1) ELSE t1.al2 END, t1.al2) AS c1
FROM qm.alpha AS t1;
GO
EXEC qm.p0001;
