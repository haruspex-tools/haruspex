-- Each aggregate PIVOT is typed with, each null where a region has no sale that year: AVG of an int and of a decimal, MIN of a
-- date, MAX of money, STDEV (null over one value too) and VARP (0 over one value) of a float.
CREATE PROCEDURE tally.sale_measures
AS
SET NOCOUNT ON;

SELECT a.region, a.[2025] AS mean_units
FROM (SELECT s.region, s.sold_in, s.units FROM tally.sale AS s) AS s
PIVOT (AVG(s.units) FOR s.sold_in IN ([2025])) AS a
ORDER BY a.region;

SELECT a.region, a.[2025] AS mean_amount
FROM (SELECT s.region, s.sold_in, s.amount FROM tally.sale AS s) AS s
PIVOT (AVG(s.amount) FOR s.sold_in IN ([2025])) AS a
ORDER BY a.region;

SELECT m.region, m.[2025] AS first_sold
FROM (SELECT s.region, s.sold_in, s.sold_on FROM tally.sale AS s) AS s
PIVOT (MIN(s.sold_on) FOR s.sold_in IN ([2025])) AS m
ORDER BY m.region;

SELECT m.region, m.[2025] AS top_price
FROM (SELECT s.region, s.sold_in, s.price FROM tally.sale AS s) AS s
PIVOT (MAX(s.price) FOR s.sold_in IN ([2025])) AS m
ORDER BY m.region;

SELECT d.region, d.[2025] AS spread
FROM (SELECT s.region, s.sold_in, s.weight FROM tally.sale AS s) AS s
PIVOT (STDEV(s.weight) FOR s.sold_in IN ([2025])) AS d
ORDER BY d.region;

SELECT v.region, v.[2025] AS variance
FROM (SELECT s.region, s.sold_in, s.weight FROM tally.sale AS s) AS s
PIVOT (VARP(s.weight) FOR s.sold_in IN ([2025])) AS v
ORDER BY v.region;
