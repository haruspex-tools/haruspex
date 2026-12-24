-- Query maker, seed 1703, shrunk.
-- claim: returned type varchar: the IR's length or digits differ
-- status: fixed
-- session: declared
-- reason: the server folds a constant sum to its value, and types REPLICATE by it as by a literal; the IR took the widest type, which is no safe answer, since ISNULL cuts to the server's
-- server: varchar(2) by the driver, where the IR says varchar(8000)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT REPLICATE(CONVERT(varchar(20), 0x, 2), 0 % 5) AS c1;
GO
EXEC qm.p0001;
