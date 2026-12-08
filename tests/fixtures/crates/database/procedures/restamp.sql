-- The options are passed as OUTPUT, so crate.stamp may replace them: the parameter stays a string.
CREATE PROCEDURE crate.restamp @options nvarchar(max)
AS
SELECT JSON_VALUE(@options, '$.mode') AS mode;
EXEC crate.stamp @doc = @options OUTPUT;
