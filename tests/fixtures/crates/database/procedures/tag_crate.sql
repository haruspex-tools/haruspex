-- Short text columns: a number or a boolean arrives as its text, which each cuts at its length without an error.
CREATE PROCEDURE crate.tag_crate @tags nvarchar(max)
AS
SELECT size, fragile, zone, depth
FROM OPENJSON(@tags) WITH (
    size varchar(3) '$.size',
    fragile varchar(4) '$.fragile',
    zone varchar(5) '$.zone',
    depth varchar(25) '$.depth'
);
