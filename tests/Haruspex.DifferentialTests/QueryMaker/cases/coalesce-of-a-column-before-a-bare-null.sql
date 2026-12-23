-- Written by hand, from the query maker's coalesce-of-a-nested-coalesce-of-nulls.
-- claim: type varchar: the IR's length or digits differ from SQL Server's
-- status: fixed
-- reason: a bare NULL after the column is an argument left, so the server folds nothing; haruspex left it out and folded to the column
-- server: varchar(40), where the IR said varchar(11)
SET QUOTED_IDENTIFIER ON;
GO
CREATE SCHEMA qm;
GO
CREATE TABLE qm.instrument
(
    kind_name varchar(11) NULL
);
GO
INSERT INTO qm.instrument (kind_name) VALUES ('barometer');
GO
CREATE PROCEDURE qm.p0001
AS
SET NOCOUNT ON;
SELECT COALESCE(CAST(NULL AS varchar(40)), t1.kind_name, NULL) AS c1 FROM qm.instrument AS t1;
GO
EXEC qm.p0001;
