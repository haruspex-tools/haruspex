-- Written by hand, from a review of the length rule.
-- claim: claim results[0][].c*: one of "a", "crate", "order" (exact)
-- status: fixed
-- reason: from level 150 the server inlines the function and folds the condition, so the IIF is varchar(1) and ISNULL cuts to it; haruspex took a call over a column as never folded
-- server: 'o', where the IR says 'a', 'crate' or 'order'
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE FUNCTION qm.f0001(@x int) RETURNS int AS BEGIN RETURN 2; END;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT ISNULL(IIF(qm.f0001(t.i) = 2, NULLIF('a', 'a'), 'crate'), 'order') AS c1
FROM (VALUES (CAST(N'crate' AS nvarchar(20)), 2)) AS t (nv, i);
GO
EXEC qm.p0001;
