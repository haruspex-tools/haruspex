-- A decimal(5,0) column under a declaration of a number from 1 to 99999: 1.5 is rounded to 2, and the call goes on.
CREATE PROCEDURE yard.count_axles @load nvarchar(max) AS
SELECT axles FROM OPENJSON(@load) WITH (axles decimal(5,0) '$.axles');
