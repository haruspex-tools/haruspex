-- Query maker, shrunk.
-- claim: type varchar: the IR's length or digits differ from SQL Server's
-- status: fixed
-- reason: the server takes a COALESCE of only NULL constants as one, so the outer COALESCE is folded to the literal; haruspex took it as never folded
-- server: varchar(1), where the IR said varchar(16)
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
SELECT COALESCE(COALESCE(CAST(NULL AS varchar(16)), NULL), 'a') AS c1 FROM qm.instrument AS t1;
GO
EXEC qm.p0001;
