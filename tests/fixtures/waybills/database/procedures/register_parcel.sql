-- A declaration that requires several keys, one a string of a least length: the value named fills each, so it is the longest here.
CREATE PROCEDURE ship.register_parcel @parcel nvarchar(max) AS
SELECT weight FROM OPENJSON(@parcel) WITH (weight decimal(9,3) '$.weight');
