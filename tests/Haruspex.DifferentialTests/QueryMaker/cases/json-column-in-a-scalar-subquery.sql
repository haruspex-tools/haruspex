-- Query maker, seed 1443, reduced by hand.
-- claim: claim results[0][].c*: a non-null value
-- status: fixed
-- reason: a scalar subquery is NULL when it returns no row, whatever its column says
-- server: NULL
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al1 json NOT NULL
);
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT (SELECT t1.al1 AS c1
FROM qm.alpha AS t1) AS c2;
GO
EXEC qm.p0001;
