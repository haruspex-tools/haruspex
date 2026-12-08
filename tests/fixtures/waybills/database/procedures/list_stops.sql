-- A strict row path: null there fails the call, which the declaration allows.
CREATE PROCEDURE ship.list_stops @trip nvarchar(max) AS
SELECT code FROM OPENJSON(@trip, 'strict $.stops') WITH (code char(3) '$.code');
