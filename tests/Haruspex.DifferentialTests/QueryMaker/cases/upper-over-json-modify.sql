-- Query maker, seed 1477.
-- claim: claim results[0][].c*: a string holding JSON
-- status: fixed
-- session: undeclared
-- reason: a function of JSON text gives text that need not be JSON: UPPER writes true and null as TRUE and NULL
-- server: {"A":[TRUE,NULL],"B":""}
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al1 nvarchar(max) NULL
);
GO
INSERT INTO qm.alpha (al1) VALUES (N'{"a":[true,null]}');
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT UPPER(JSON_MODIFY(t1.al1, '$.b', N'')) AS c1
FROM qm.alpha AS t1;
GO
EXEC qm.p0001;
