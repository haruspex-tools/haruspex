-- Quiet: a tinyint column under a declaration of an integer from 0 and below 256, which is its range.
CREATE PROCEDURE yard.count_bays @load nvarchar(max) AS
SELECT bays FROM OPENJSON(@load) WITH (bays tinyint '$.bays');
