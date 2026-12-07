-- ISJSON lets text that isn't JSON through to the RETURN, so @manifest stays a string: its first use stops inference.
CREATE PROCEDURE crate.check_manifest @manifest nvarchar(max)
AS
IF ISJSON(@manifest) = 0
    RETURN;
SELECT JSON_VALUE(@manifest, '$.ref') AS ref;
