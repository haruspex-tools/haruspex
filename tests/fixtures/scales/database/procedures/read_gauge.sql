-- A real column under a declaration of any number: 3.4028236e38 is past its range.
CREATE PROCEDURE yard.read_gauge @gauge nvarchar(max) AS
SELECT reading FROM OPENJSON(@gauge) WITH (reading real '$.reading');
