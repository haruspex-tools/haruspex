-- INSERT ... EXEC takes the callee's columns by place, so its unnamed ones reach the table typed.
CREATE PROCEDURE tallies.customer_counts
AS
SET NOCOUNT ON;

DECLARE @totals TABLE (customer_id int NOT NULL, code nvarchar(20) NOT NULL, sales int NULL, amount decimal(38, 2) NULL);
INSERT INTO @totals EXEC tallies.customer_totals;

SELECT t.customer_id, t.code, t.sales, t.amount
FROM @totals AS t
ORDER BY t.customer_id;
GO
