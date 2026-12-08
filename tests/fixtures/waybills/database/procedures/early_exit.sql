-- Quiet: a statement before the read may end the call without an error, so the read isn't certain to run.
CREATE PROCEDURE ship.early_exit @lines nvarchar(max) AS
IF JSON_VALUE(@lines, '$.skip') = 1 RETURN;
SELECT sku FROM OPENJSON(@lines, '$.items') WITH (sku varchar(20) 'strict $.sku');
