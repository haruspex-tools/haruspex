-- Query maker, seed 1443, reduced by hand.
-- claim: claim results[0][].c*: a non-null value
-- status: fixed
-- reason: a CASE with no ELSE is NULL where no WHEN is met, whatever its branch's column says
-- server: NULL
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO

CREATE TABLE qm.alpha
(
    al1 int NOT NULL,
    al2 json NOT NULL
);
GO
INSERT INTO qm.alpha (al1, al2) VALUES (1, N'{}');
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT CASE WHEN t1.al1 = 5 THEN t1.al2 END AS c1 FROM qm.alpha AS t1;
GO
EXEC qm.p0001;
