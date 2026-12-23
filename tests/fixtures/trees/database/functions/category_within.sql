-- A category and the one it is in, a pair whose second item is null for a category in none.
CREATE FUNCTION cat.category_within (@category_id int)
RETURNS nvarchar(max)
AS
BEGIN
    DECLARE @json nvarchar(max);
    SET @json = (
        SELECT json_array('in', json_query(cat.category_within(c.parent_id)) NULL ON NULL) AS within
        FROM cat.category AS c
        WHERE c.category_id = @category_id
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    RETURN @json;
END;
GO
