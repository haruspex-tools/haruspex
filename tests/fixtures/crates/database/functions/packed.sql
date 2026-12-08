-- A multi-statement function, whose body runs as a procedure's does.
CREATE FUNCTION crate.packed (@lines nvarchar(max))
RETURNS @packed TABLE (sku varchar(20) NOT NULL, packing nvarchar(max) NULL)
AS
BEGIN
    INSERT @packed (sku, packing)
    SELECT sku, packing FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', packing nvarchar(max) '$.packing' AS JSON);
    RETURN;
END;
