-- A smallmoney column under a declaration of a number from 0 to 1000000: 214748.36475 rounds past its range.
CREATE PROCEDURE yard.charge_fee @charge nvarchar(max) AS
SELECT fee FROM OPENJSON(@charge) WITH (fee smallmoney '$.fee');
