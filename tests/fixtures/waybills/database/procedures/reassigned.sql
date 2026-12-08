-- Quiet: the parameter is assigned before it is read, so the read doesn't see what the caller sent.
CREATE PROCEDURE ship.reassigned @route nvarchar(max) AS
SET @route = N'{"depot":"north"}';
SELECT JSON_VALUE(@route, 'strict $.depot') AS depot;
