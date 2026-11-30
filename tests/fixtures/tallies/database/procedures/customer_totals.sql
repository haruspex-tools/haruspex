-- Three columns without a name after a named one, the first never NULL (concat never returns NULL): the mssql driver hands them
-- over under the key "" as an array of all three, in order, each NULL kept.
CREATE PROCEDURE tallies.customer_totals
AS
SET NOCOUNT ON;

SELECT s.customer_id, concat(N'C', s.customer_id), count(*), sum(s.amount)
FROM tallies.sale AS s
GROUP BY s.customer_id
ORDER BY s.customer_id;
GO
