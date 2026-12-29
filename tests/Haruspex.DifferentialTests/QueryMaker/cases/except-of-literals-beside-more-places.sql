-- claim: returned type decimal: the IR's length or digits differ
-- status: fixed
-- reason: an EXCEPT of int literals counts its first query's digits, as an INTERSECT does; the IR counted an int's 10, so its schema refused the smaller value
-- server: decimal(38,37) by the driver and 1E-30 for the smaller value, where the IR said decimal(38,28)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT CAST(0.000000000000000000000000000001 AS decimal(38,38)) AS c1 UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 4) AS q;
GO
EXEC qm.p0001;
