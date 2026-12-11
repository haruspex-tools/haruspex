-- Quiet: a float column, read from a json parameter, whose text the generated function checks for a number the json type would
-- change or refuse.
CREATE PROCEDURE yard.log_tare @tare json AS
SELECT tare FROM OPENJSON(@tare) WITH (tare float '$.tare');
