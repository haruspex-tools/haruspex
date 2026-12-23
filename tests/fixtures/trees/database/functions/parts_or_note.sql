-- An assembly's parts in a map by name, each one of two objects or null: its own parts, or a note that it is used once.
CREATE FUNCTION bom.parts_or_note (@part_id int)
RETURNS nvarchar(max)
AS
BEGIN
    DECLARE @json nvarchar(max);
    SET @json = (
        SELECT json_query((
            SELECT json_objectagg(part.name : json_query(CASE
                WHEN part.kind = 'assembly' OR c.quantity > 1 THEN bom.parts_or_note(c.part_id)
                ELSE json_object('note': 'used once')
            END))
            FROM bom.component AS c JOIN bom.part AS part ON part.part_id = c.part_id
            WHERE c.assembly_id = p.part_id
        )) AS parts
        FROM bom.part AS p
        WHERE p.part_id = @part_id AND p.kind = 'assembly'
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
    RETURN @json;
END;
GO
