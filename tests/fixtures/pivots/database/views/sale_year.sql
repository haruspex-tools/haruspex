-- The sales with only what a yearly report reads.
CREATE VIEW tally.sale_year
AS
SELECT s.region, s.sold_in, s.amount
FROM tally.sale AS s;
