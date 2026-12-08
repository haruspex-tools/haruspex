-- A strict WITH column of a scalar type: an object there fails the call, which the declaration allows.
CREATE PROCEDURE ship.weigh @parcel nvarchar(max) AS
SELECT weight FROM OPENJSON(@parcel) WITH (weight decimal(9,3) 'strict $.weight');
