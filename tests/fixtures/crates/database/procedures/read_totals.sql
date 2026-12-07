-- A column of each kind converts its value from the JSON text: numbers past 2^53 arrive as their digits.
CREATE PROCEDURE crate.read_totals @counts nvarchar(max)
AS
SELECT total, weight, fragile, packed, crate_id
FROM OPENJSON(@counts) WITH (
    total    bigint           '$.total',
    weight   decimal(9, 2)    '$.weight',
    fragile  bit              '$.fragile',
    packed   date             '$.packed',
    crate_id uniqueidentifier '$.crateId');
