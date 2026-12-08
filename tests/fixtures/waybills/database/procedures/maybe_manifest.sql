-- Quiet: the same declaration as ship.read_manifest's, whose top may be a string, but the read is inside an IF, so a call may not run it.
CREATE PROCEDURE ship.maybe_manifest @manifest nvarchar(max), @check bit AS
IF @check = 1
    SELECT JSON_VALUE(@manifest, '$.ref') AS ref;
