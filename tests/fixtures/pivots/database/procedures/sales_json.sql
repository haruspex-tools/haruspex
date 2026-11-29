-- PIVOT under FOR JSON PATH: a key whose value is NULL is left out, so a region without a 2025 sale has no "2025".
CREATE PROCEDURE tally.sales_json
AS
SET NOCOUNT ON;

SELECT p.region, p.[2025] AS y2025, p.[2026] AS y2026
FROM (SELECT s.region, s.sold_in, s.amount FROM tally.sale AS s) AS s
PIVOT (SUM(s.amount) FOR s.sold_in IN ([2025], [2026])) AS p
ORDER BY p.region
FOR JSON PATH;
