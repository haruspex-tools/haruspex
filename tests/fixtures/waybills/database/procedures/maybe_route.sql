-- Quiet: the strict read is inside an IF, so a call may not run it.
CREATE PROCEDURE ship.maybe_route @route nvarchar(max), @check bit AS
IF @check = 1
    SELECT JSON_VALUE(@route, 'strict $.depot') AS depot;
