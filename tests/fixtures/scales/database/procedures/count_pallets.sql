-- A tinyint column under a declaration of any integer: 256, past its range, fails under the declared session.
CREATE PROCEDURE yard.count_pallets @load nvarchar(max) AS
SELECT pallets FROM OPENJSON(@load) WITH (pallets tinyint '$.pallets');
