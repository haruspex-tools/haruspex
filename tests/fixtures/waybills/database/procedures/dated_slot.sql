-- Quiet: day is a string of format date, which a date column converts.
CREATE PROCEDURE ship.dated_slot @slot nvarchar(max) AS
SELECT day FROM OPENJSON(@slot) WITH (day date '$.day');
