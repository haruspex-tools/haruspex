-- Compound arithmetic: a total and a count summed over the sales up to a point, each kept in its declared type (the count a
-- tinyint, though tinyint + 1 is int), a total carried down a temporary table by UPDATE, a share divided and rounded to two
-- places, an int multiplied by a decimal and cut back to an int, a bonus that may be NULL, and a datetime moved by days.
CREATE PROCEDURE flow.sale_totals
    @upto int,
    @bonus decimal(9, 2)
AS
SET NOCOUNT ON;

DECLARE @total decimal(9, 2) = 0, @sales tinyint = 0;
SELECT @total += s.amount, @sales += 1 FROM flow.sale AS s WHERE s.sale_id <= @upto;

CREATE TABLE #paid (sale_id int NOT NULL PRIMARY KEY, amount decimal(9, 2) NOT NULL);
INSERT INTO #paid (sale_id, amount) SELECT s.sale_id, s.amount FROM flow.sale AS s WHERE s.sale_id <= @upto;
DECLARE @running decimal(11, 2) = 0;
UPDATE #paid SET @running += amount;

DECLARE @share decimal(9, 2) = 100, @scaled int = 3, @with_bonus decimal(9, 2) = 1, @counted datetime = '2026-01-01';
SET @share /= 3;
SET @scaled *= 1.5;
SET @with_bonus += @bonus;
SET @counted += @sales;

SELECT @total AS total, @sales AS sales, @running AS running, @share AS share, @scaled AS scaled,
       @with_bonus AS with_bonus, @counted AS counted;
