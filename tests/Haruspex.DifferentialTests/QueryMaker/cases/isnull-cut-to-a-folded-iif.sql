-- Written by hand, from the query maker's stuff-from-a-constant-sum.
-- claim: claim results[0][].c*: one of "a", "order" (exact)
-- status: fixed
-- reason: the server folds the IIF though it names a column, so LEFT is nvarchar(1) and ISNULL cuts to it; haruspex took the column as proof that nothing folds
-- server: N'o', where the IR says 'a' or 'order'
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), LEFT(t.nv, IIF(1 = 1, 1, t.i))), 'order') AS c1
FROM (VALUES (CAST(N'crate' AS nvarchar(20)), 2)) AS t (nv, i);
GO
EXEC qm.p0001;
