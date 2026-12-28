-- Written by hand, from a search of every kind of CASE over JSON.
-- claim: claim results[0][].c*<json>.j: one of 2 types
-- status: fixed
-- reason: in a query without a FROM, a constructor writes a CASE over nvarchar(max) JSON as text where the plan doesn't fold it
-- server: {"j":"{\"a\":1}"}, where the IR says j is an object
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE PROCEDURE qm.p0001 @n int
AS
SET NOCOUNT ON;
SELECT JSON_OBJECT('j': IIF(@n = 2, JSON_OBJECT('a': 1), JSON_OBJECT())) AS c1;
GO
EXEC qm.p0001 @n = 2;
