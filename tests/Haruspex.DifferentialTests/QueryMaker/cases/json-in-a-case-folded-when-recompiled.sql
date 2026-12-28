-- Written by hand, from a search of every kind of CASE over JSON.
-- claim: claim results[0][].c*<json>.j: an array
-- status: fixed
-- reason: a parameter compared under RECOMPILE folds the CASE to JSON of a type shorter than nvarchar(max), which a constructor writes as text
-- server: {"j":"[]"}, where the IR says j is an array or null
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001 @n int
AS
SET NOCOUNT ON;
SELECT JSON_OBJECT('j': IIF(@n = 2, JSON_QUERY('[]'), (SELECT 1 AS a FOR JSON PATH))) AS c1
OPTION (RECOMPILE);
GO
EXEC qm.p0001 @n = 2;
