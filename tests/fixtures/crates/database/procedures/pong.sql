CREATE PROCEDURE crate.pong @doc nvarchar(max)
AS
IF JSON_VALUE(@doc, '$.depth') > 1
    EXEC crate.ping @doc = @doc;
SELECT JSON_VALUE(@doc, '$.depth') AS depth;
