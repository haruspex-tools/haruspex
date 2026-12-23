-- Query maker, seed 1525, shrunk.
-- claim: type nvarchar: the IR's length or digits differ from SQL Server's
-- status: open
-- reason: the server folds a constant sum to its value, and types STUFF by it as by a literal; the IR's type is wider, so no value breaks it
-- server: nvarchar(2), where the IR says nvarchar(4000)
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
