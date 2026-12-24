-- Query maker, shrunk.
-- claim: type: the IR says numeric, SQL Server describes decimal
-- status: fixed
-- reason: the server folds an IIF whose condition is a constant to the branch that is left and describes its type alone
-- server: decimal(19,4), where the IR said numeric(19,4)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4))) AS c1;
GO
EXEC qm.p0001;
