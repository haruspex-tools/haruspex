-- Written by hand, from a review of the length rule.
-- claim: claim results[0][].c*: one of "a", "crate", "order" (exact)
-- status: fixed
-- reason: the server drops a cast that changes nothing around a returned parameter, inlines the constant given for it and folds the condition; haruspex read a parameter as its argument only where it was returned alone
-- server: 'o', where the IR says 'a', 'crate' or 'order'
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE FUNCTION qm.f0001(@x int, @y int) RETURNS int AS BEGIN RETURN CAST(@y AS int); END;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT ISNULL(IIF(qm.f0001(t.i, 2) = 2, NULLIF('a', 'a'), 'crate'), 'order') AS c1
FROM (VALUES (CAST(N'crate' AS nvarchar(20)), 2)) AS t (nv, i);
GO
EXEC qm.p0001;
