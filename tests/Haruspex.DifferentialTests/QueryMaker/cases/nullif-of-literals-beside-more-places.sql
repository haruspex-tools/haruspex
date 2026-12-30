-- claim: returned type decimal: the IR's length or digits differ
-- status: fixed
-- reason: NULLIF of an int literal is folded to it and counts its digits; the IR counted an int's 10, so its schema refused the smaller value
-- server: decimal(38,33) by the driver and 1E-30 for the smaller value, where the IR said decimal(38,28)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT CAST(0.000000000000000000000000000001 AS decimal(38,38)) AS c1 UNION ALL SELECT NULLIF(70000, 4);
GO
EXEC qm.p0001;
