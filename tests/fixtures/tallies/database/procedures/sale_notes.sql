-- One column without a name that may be NULL, beside named ones: the key "" holds the value or null, and is always there.
CREATE PROCEDURE tallies.sale_notes
AS
SET NOCOUNT ON;

SELECT s.sale_id, s.note + N'.', s.amount
FROM tallies.sale AS s
ORDER BY s.sale_id;
GO
