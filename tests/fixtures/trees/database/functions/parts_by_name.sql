-- An assembly's parts in a map by name, each with its own: null for one that isn't an assembly.
CREATE FUNCTION bom.parts_by_name (@part_id int)
RETURNS nvarchar(max)
AS
BEGIN
    DECLARE @json nvarchar(max);
    SET @json = (
        SELECT json_query((
            SELECT json_objectagg(part.name : json_query(bom.parts_by_name(c.part_id)))
            FROM bom.component AS c JOIN bom.part AS part ON part.part_id = c.part_id
            WHERE c.assembly_id = p.part_id
        )) AS parts
        FROM bom.part AS p
        WHERE p.part_id = @part_id AND p.kind = 'assembly'
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    RETURN @json;
END;
GO
