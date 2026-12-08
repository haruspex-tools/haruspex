-- Passes an nvarchar note to crate.note_label's varchar one, which replaces a character outside its code page, in a key too:
-- the parameter stays a string.
CREATE PROCEDURE crate.label_note @note nvarchar(max)
AS
SELECT JSON_VALUE(@note, '$.style') AS style;
EXEC crate.note_label @note = @note;
