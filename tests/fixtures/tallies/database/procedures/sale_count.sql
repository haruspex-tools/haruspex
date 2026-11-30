-- One column without a name: the value of the key "".
CREATE PROCEDURE tallies.sale_count
AS
SET NOCOUNT ON;

SELECT count(*) FROM tallies.sale;
GO
