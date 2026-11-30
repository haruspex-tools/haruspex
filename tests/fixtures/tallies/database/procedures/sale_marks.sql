-- Two columns without a name, the first of which may be NULL: the mssql driver drops a NULL before the first value, so the key
-- "" is a value in one row and an array in another, and is unknown.
CREATE PROCEDURE tallies.sale_marks
AS
SET NOCOUNT ON;

SELECT s.sale_id, s.note + N'!', s.sale_id * 10
FROM tallies.sale AS s
ORDER BY s.sale_id;
GO
