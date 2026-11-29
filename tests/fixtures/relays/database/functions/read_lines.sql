-- A CLR reader of a file of JSON lines: a row for each line. Its payload's JSON is declared below, on the column.
CREATE FUNCTION io.read_lines(@path nvarchar(260)) RETURNS TABLE (line_no int, payload nvarchar(max))
    AS EXTERNAL NAME FileTools.[Lines].ReadAll;
GO
EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'schemas/stock-line.schema.json',
    N'SCHEMA', N'io', N'FUNCTION', N'read_lines', N'COLUMN', N'payload';
