-- A UNION takes its first query's names: the second query's alias names nothing, and the first column has no name.
CREATE PROCEDURE tallies.sale_codes
AS
SET NOCOUNT ON;

SELECT s.sale_id + 0, s.customer_id AS customer_id
FROM tallies.sale AS s
UNION ALL
SELECT s.sale_id AS code, s.customer_id + 0
FROM tallies.sale AS s;
GO
