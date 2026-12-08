-- Reads a varchar note: a character outside the code page is replaced on the way in.
CREATE PROCEDURE crate.note_label @note varchar(max)
AS
SELECT JSON_VALUE(@note, '$.text') AS text;
