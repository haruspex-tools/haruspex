-- A declaration whose top may be a string: every JSON read fails on one (13609), and this one is certain to run.
CREATE PROCEDURE ship.read_manifest @manifest nvarchar(max) AS
SELECT JSON_VALUE(@manifest, '$.ref') AS ref;
