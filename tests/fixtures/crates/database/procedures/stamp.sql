-- Sets its parameter, so a caller passing one as OUTPUT may get another value back.
CREATE PROCEDURE crate.stamp @doc nvarchar(max) OUTPUT
AS
SET @doc = JSON_MODIFY(@doc, '$.stamped', 1);
