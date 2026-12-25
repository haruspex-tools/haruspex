-- Query maker, shrunk.
-- claim: type nvarchar: the IR's length or digits differ from SQL Server's
-- status: fixed
-- reason: the server folds a COALESCE whose first argument is a literal to that literal and describes its type alone
-- server: nvarchar(1), where the IR said nvarchar(11)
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
SELECT COALESCE(N'', t1.kind_name) AS c1 FROM qm.instrument AS t1;
GO
EXEC qm.p0001;
