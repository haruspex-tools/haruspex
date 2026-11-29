-- The invoices, from an operation whose document lists 200 and 404 and no default: a reply of another status (a gateway's 401,
-- say) may hold any body, so the body is unknown, saying why.
CREATE PROCEDURE billing.list_invoices AS
DECLARE @response nvarchar(max);
EXEC sys.sp_invoke_external_rest_endpoint @url = N'https://billing.example/v2/invoices?unpaid=1', @method = N'GET', @response = @response OUTPUT;
SELECT JSON_QUERY(@response, '$.result') AS body;
