-- Trees with a null inside a map, an array, a tuple and a union, not only at a key.
CREATE PROCEDURE bom.show_nested
    @part_id int,
    @category_id int
AS
SET NOCOUNT ON;

SELECT json_query(bom.parts_by_name(@part_id)) AS by_name,
       json_query(bom.parts_in_a_list(@part_id)) AS in_a_list,
       json_query(bom.parts_or_note(@part_id)) AS or_note,
       json_query(bom.rows_by_name(@part_id)) AS rows_by_name,
       json_query(cat.category_within(@category_id)) AS within
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
GO
