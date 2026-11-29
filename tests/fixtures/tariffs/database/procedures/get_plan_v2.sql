-- One plan from version 2 of the service, whose OpenAPI document the config file names: a plan for 200, a problem for any other
-- status (default), so the body is either.
CREATE PROCEDURE billing.get_plan_v2 @plan_id int AS
DECLARE @response nvarchar(max), @url nvarchar(200) = N'https://billing.example/v2/plans/' + CAST(ISNULL(@plan_id, 0) AS nvarchar(11));
EXEC sys.sp_invoke_external_rest_endpoint @url = @url, @method = N'GET', @response = @response OUTPUT;
SELECT JSON_VALUE(@response, '$.result.name') AS name, JSON_VALUE(@response, '$.result.title') AS problem, JSON_QUERY(@response, '$.result') AS body;
