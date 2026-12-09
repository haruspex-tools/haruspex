-- A decimal(5,2) column under a declaration of a number from 0: 999.995 rounds to 1000.00, past its range.
CREATE PROCEDURE yard.weigh_load @load nvarchar(max) AS
SELECT tonnes FROM OPENJSON(@load) WITH (tonnes decimal(5,2) '$.tonnes');
