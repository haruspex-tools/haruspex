-- A WHERE on a pivoted column proves it non-null, as over any relation.
CREATE PROCEDURE tally.strong_regions
AS
SET NOCOUNT ON;

SELECT p.region, p.[2025]
FROM (SELECT s.region, s.sold_in, s.amount FROM tally.sale AS s) AS s
PIVOT (SUM(s.amount) FOR s.sold_in IN ([2025])) AS p
WHERE p.[2025] > 0
ORDER BY p.region;
