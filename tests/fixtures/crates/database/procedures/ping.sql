-- crate.ping and crate.pong pass the document to each other: a cycle, which isn't followed, so each stays a string.
CREATE PROCEDURE crate.ping @doc nvarchar(max)
AS
IF JSON_VALUE(@doc, '$.depth') > 0
    EXEC crate.pong @doc = @doc;
SELECT JSON_VALUE(@doc, '$.depth') AS depth;
