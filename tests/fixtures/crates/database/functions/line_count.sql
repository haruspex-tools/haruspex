-- A scalar function whose last statement returns the number of rows, null where there are none; each row must have a sku.
CREATE FUNCTION crate.line_count (@lines nvarchar(max))
RETURNS int
AS
BEGIN
    RETURN (SELECT NULLIF(COUNT(*), 0) FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku'));
END;
