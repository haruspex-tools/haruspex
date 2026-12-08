-- Quiet here: the declared object is closed and has no key hub, which HAR2102 says of the path already.
CREATE PROCEDURE ship.closed_route @route nvarchar(max) AS
SELECT JSON_VALUE(@route, 'strict $.hub') AS hub;
