-- An int column under a declaration of strings of at least three characters: the witness is three letters, none of which converts.
CREATE PROCEDURE ship.count_boxes @load nvarchar(max) AS
SELECT boxes FROM OPENJSON(@load) WITH (boxes int '$.boxes');
