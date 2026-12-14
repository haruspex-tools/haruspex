CREATE PROCEDURE aviary.retire_keeper
AS
DROP LOGIN nest_keeper;
SELECT 1 AS retired;
