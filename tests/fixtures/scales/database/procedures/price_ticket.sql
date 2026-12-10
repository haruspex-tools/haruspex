-- Quiet: a decimal(9,2) column under a declaration of a multiple of 0.01 within its range, which it holds.
CREATE PROCEDURE yard.price_ticket @ticket nvarchar(max) AS
SELECT price FROM OPENJSON(@ticket) WITH (price decimal(9,2) '$.price');
