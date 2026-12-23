-- An assembly's parts as rows, each holding a map of one name to that part's own rows: null for one without any. A line of 1000
-- or more is a row without a map.
CREATE FUNCTION bom.rows_by_name (@part_id int)
RETURNS nvarchar(max)
AS
BEGIN
    DECLARE @json nvarchar(max);
    SET @json = (
        SELECT json_query((SELECT json_objectagg(part.name : json_query(bom.rows_by_name(part.part_id))) FROM bom.part AS part WHERE part.part_id = c.part_id AND c.quantity < 1000)) AS parts
        FROM bom.component AS c
        WHERE c.assembly_id = @part_id
        ORDER BY c.part_id
        FOR JSON PATH);
    RETURN @json;
END;
GO
