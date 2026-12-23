-- Written by hand, from a review of the length rule.
-- claim: claim results[0][].c*: one of "a", "crate", "order" (exact)
-- status: fixed
-- reason: a variable declared and never set is NULL in a function the server inlines, so the condition folds; haruspex took every variable as never folded
-- server: 'o', where the IR says 'a', 'crate' or 'order'
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE FUNCTION qm.f0001(@x int) RETURNS int AS BEGIN DECLARE @z int; RETURN @z; END;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT ISNULL(IIF(qm.f0001(t.i) IS NULL, NULLIF('a', 'a'), 'crate'), 'order') AS c1
FROM (VALUES (CAST(N'crate' AS nvarchar(20)), 2)) AS t (nv, i);
GO
EXEC qm.p0001;
