-- PIVOT with nothing left to group by: at most one row, none when there are no sales. Its columns are named as the IN list
-- writes them, [02025] too, which converts to 2025. Read through a view and through a CTE.
CREATE PROCEDURE tally.year_totals
AS
SET NOCOUNT ON;

SELECT t.[2025], t.[02025], t.[2026]
FROM (SELECT y.sold_in, y.amount FROM tally.sale_year AS y) AS y
PIVOT (SUM(y.amount) FOR y.sold_in IN ([2025], [02025], [2026])) AS t;

WITH yearly AS (SELECT y.region, y.sold_in, y.amount FROM tally.sale_year AS y)
SELECT p.region, p.[2026]
FROM yearly
PIVOT (MAX(amount) FOR sold_in IN ([2026])) AS p
ORDER BY p.region;
