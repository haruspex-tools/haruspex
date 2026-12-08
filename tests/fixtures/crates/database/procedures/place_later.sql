-- Calls a procedure the project doesn't have: SQL Server creates it, and every call fails (2812). The parameter stays a string.
CREATE PROCEDURE crate.place_later @lines nvarchar(max)
AS
SELECT JSON_VALUE(@lines, '$.ref') AS ref;
EXEC crate.not_built @lines = @lines;
