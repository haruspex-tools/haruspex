-- mode is read strict as a scalar by a statement certain to run; limits is kept whole when it is an object or an array.
CREATE PROCEDURE crate.set_mode @options nvarchar(max)
AS
DECLARE @mode nvarchar(10) = JSON_VALUE(@options, 'strict $.mode');
DECLARE @limits nvarchar(max) = JSON_QUERY(@options, '$.limits');
SELECT @mode AS mode, @limits AS limits;
