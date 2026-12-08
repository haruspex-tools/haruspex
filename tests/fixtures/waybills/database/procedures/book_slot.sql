-- A date column: a string that isn't a date fails the call.
CREATE PROCEDURE ship.book_slot @slot nvarchar(max) AS
SELECT day FROM OPENJSON(@slot) WITH (day date '$.day');
