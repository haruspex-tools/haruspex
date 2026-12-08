-- The call is inside TRY, whose CATCH takes a missing sku and returns 1: nothing is required.
CREATE PROCEDURE crate.try_place @lines nvarchar(max)
AS
SET NOCOUNT ON;
BEGIN TRY
    EXEC crate.place_lines @lines = @lines;
END TRY
BEGIN CATCH
    RETURN 1;
END CATCH;
