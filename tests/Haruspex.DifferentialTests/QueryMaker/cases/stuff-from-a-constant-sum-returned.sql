-- Query maker, seed 1525, shrunk.
-- claim: returned type nvarchar: the IR's length or digits differ
-- status: open
-- reason: the server folds a constant sum to its value, and types STUFF by it as by a literal; the IR's type is wider, so no value breaks it
-- server: nvarchar(2) by the driver, where the IR says nvarchar(4000)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT STUFF(N'', 0 % 5, 1, N'zz') AS c1;
GO
EXEC qm.p0001;
