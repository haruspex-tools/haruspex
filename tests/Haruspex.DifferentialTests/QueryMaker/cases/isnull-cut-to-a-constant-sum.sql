-- Written by hand, from the query maker's stuff-from-a-constant-sum.
-- claim: claim results[0][].c*: one of "a", "order" (exact)
-- status: fixed
-- reason: ISNULL cuts to its first argument's type, whose width the server folds from the sum; haruspex took the widest and kept the value whole
-- server: N'o', where the IR says 'a' or 'order'
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), REPLICATE(N'', 0 - 1)), 'order') AS c1;
GO
EXEC qm.p0001;
