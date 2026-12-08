-- The call is in a branch, so it may not run: the keys place_lines reads are taken, but none is required.
CREATE PROCEDURE crate.maybe_place @lines nvarchar(max), @confirm bit
AS
SET NOCOUNT ON;
SELECT @confirm AS confirmed;
IF @confirm = 1
    EXEC crate.place_lines @lines = @lines;
