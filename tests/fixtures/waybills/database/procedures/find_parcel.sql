-- A uniqueidentifier column: a number, or a string that isn't a GUID, fails the call.
CREATE PROCEDURE ship.find_parcel @query nvarchar(max) AS
SELECT id FROM OPENJSON(@query) WITH (id uniqueidentifier '$.id');
