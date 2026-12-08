-- A strict JSON_VALUE as the whole value of a SET: certain to run, so a route without its depot fails the call.
CREATE PROCEDURE ship.set_route @route nvarchar(max) AS
DECLARE @depot nvarchar(20);
SET @depot = JSON_VALUE(@route, 'strict $.depot');
SELECT @depot AS depot;
