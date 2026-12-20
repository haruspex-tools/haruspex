-- Compound assignments to columns: amounts in a temporary table raised by a bonus that may be NULL and scaled, each stored in the
-- column's type (decimal(9,2), though the product has more places), a count of touches kept as a tinyint and returned beside it
-- by SET @v = c += 1, which gives the variable the value the column stores, a channel marked by ||=, and flags set through a
-- MERGE's UPDATE. Read through OUTPUT and after.
CREATE PROCEDURE flow.sale_adjustments
    @upto int,
    @bonus decimal(9, 2)
AS
SET NOCOUNT ON;

CREATE TABLE #adjusted (sale_id int NOT NULL PRIMARY KEY, amount decimal(9, 2) NULL, touched tinyint NOT NULL, channel varchar(7) NOT NULL);
INSERT INTO #adjusted (sale_id, amount, touched, channel) SELECT s.sale_id, s.amount, 0, s.channel FROM flow.sale AS s WHERE s.sale_id <= @upto;

DECLARE @last tinyint = 0;
UPDATE #adjusted SET amount += @bonus, @last = touched += 1, channel ||= '+'
OUTPUT inserted.sale_id, inserted.amount, inserted.touched, inserted.channel;

UPDATE #adjusted SET amount *= 1.105;

MERGE #adjusted AS a USING (SELECT s.sale_id FROM flow.sale AS s WHERE s.sale_id <= @upto) AS s (sale_id) ON a.sale_id = s.sale_id
WHEN MATCHED THEN UPDATE SET touched |= 2;

SELECT sale_id, amount, touched, channel FROM #adjusted;
SELECT @last AS last_touched;
