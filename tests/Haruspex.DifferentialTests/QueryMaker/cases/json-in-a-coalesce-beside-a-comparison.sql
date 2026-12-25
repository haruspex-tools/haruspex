-- Query maker, seed 1614, reduced by hand.
-- claim: crash: InvalidOperationException in BuiltInType.RanksAtLeast
-- status: fixed
-- session: declared
-- reason: haruspex ranks the types of a COALESCE to find a comparison's operand types, and json has no rank there
-- server: creates it, and returns no rows
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al1 json NOT NULL,
    al2 date NULL
);
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT 0 AS c1
FROM (SELECT COALESCE(CASE WHEN 1 = 1 THEN t1.al1 END, t1.al1) AS c1, t1.al2 AS c2
FROM qm.alpha AS t1) AS d2
WHERE d2.c2 > d2.c2;
GO
EXEC qm.p0001;
