-- A strict path from the top: an array there fails the call, and the declaration allows one.
CREATE PROCEDURE ship.first_depot @depots nvarchar(max) AS
DECLARE @depot nvarchar(20) = JSON_VALUE(@depots, 'strict $.depot');
SELECT @depot AS depot;
