-- Seed for tests/fixtures/tallies. Invented data chosen to reach each case a column without a name allows: a sale with a note
-- and one without, so that an unnamed column is NULL in one row and a value in another, and a customer with two sales.
INSERT INTO tallies.sale (sale_id, customer_id, amount, note)
VALUES (1, 100, 12.50, N'gift'),
       (2, 100, 3.00, NULL),
       (3, 200, 99.99, N'trade');
