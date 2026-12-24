-- Query maker, seed 1602, shrunk.
-- claim: claim results[0][].c*: a non-null value
-- status: fixed
-- session: declared
-- reason: a join under OUTER APPLY may find no row, so its ON proves nothing of the outer row's column
-- server: NULL
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al4 tinyint NULL
);
GO
INSERT INTO qm.alpha (al4) VALUES (NULL);
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT t2.al4 AS c1
FROM qm.alpha AS t2
OUTER APPLY (qm.alpha AS t3
INNER JOIN (SELECT 0 AS c2) AS d7 ON t2.al4 = 0);
GO
EXEC qm.p0001;
