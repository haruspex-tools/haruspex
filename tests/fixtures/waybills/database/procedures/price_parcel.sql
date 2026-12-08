-- A money column: a boolean fails the call.
CREATE PROCEDURE ship.price_parcel @quote nvarchar(max) AS
SELECT price FROM OPENJSON(@quote) WITH (price money '$.price');
