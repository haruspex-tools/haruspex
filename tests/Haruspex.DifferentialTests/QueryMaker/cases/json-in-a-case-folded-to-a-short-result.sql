-- Written by hand, from a search of every kind of CASE over JSON.
-- claim: claim results[0][].c*<json>.j: an object
-- status: fixed
-- reason: folded to JSON of a type shorter than nvarchar(max), a CASE in a constructor is text; haruspex took it as JSON whatever it folds to
-- server: {"j":"{}"}, where the IR says j is an object
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT JSON_OBJECT('j': IIF(1 = 1, JSON_QUERY('{}'), JSON_OBJECT())) AS c1;
GO
EXEC qm.p0001;
