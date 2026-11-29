-- PIVOT over a derived table: one row per region, a NULL region its own group and a region with no sale in a year listed
-- (east) still a row. SUM is null where a region has no sale that year; COUNT and COUNT_BIG are 0 there.
CREATE PROCEDURE tally.sales_by_year
AS
SET NOCOUNT ON;

SELECT p.region, p.[2025], p.[2026]
FROM (SELECT s.region, s.sold_in, s.amount FROM tally.sale AS s) AS s
PIVOT (SUM(s.amount) FOR s.sold_in IN ([2025], [2026])) AS p
ORDER BY p.region;

SELECT c.region, c.[2025] AS sales_2025, c.[2026] AS sales_2026
FROM (SELECT s.region, s.sold_in, s.units FROM tally.sale AS s) AS s
PIVOT (COUNT(s.units) FOR s.sold_in IN ([2025], [2026])) AS c
ORDER BY c.region;

SELECT b.region, b.[2025] AS sales_2025
FROM (SELECT s.region, s.sold_in, s.units FROM tally.sale AS s) AS s
PIVOT (COUNT_BIG(s.units) FOR s.sold_in IN ([2025])) AS b
ORDER BY b.region;
