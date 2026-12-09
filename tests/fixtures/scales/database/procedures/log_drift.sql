-- Quiet: a float column, past whose range no number a double holds is.
CREATE PROCEDURE yard.log_drift @gauge nvarchar(max) AS
SELECT drift FROM OPENJSON(@gauge) WITH (drift float '$.drift');
