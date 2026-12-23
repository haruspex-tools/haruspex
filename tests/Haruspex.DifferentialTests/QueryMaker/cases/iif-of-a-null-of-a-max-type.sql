-- Written by hand, from the query maker's coalesce-of-a-nested-coalesce-of-nulls.
-- claim: type varchar: the IR's length or digits differ from SQL Server's
-- status: fixed
-- reason: a NULL of varchar(max) is no NULL constant, so the server does not fold the condition; haruspex folded to the literal
-- server: varchar(16), where the IR said varchar(1)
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
SELECT IIF(CAST(NULL AS varchar(max)) IS NULL, 'a', CAST(NULL AS varchar(16))) AS c1 FROM qm.instrument AS t1;
GO
EXEC qm.p0001;
