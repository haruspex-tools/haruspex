-- Each request with its plan, nested as the declared JSON; NULL where the service returned nothing, so the key may be left out.
CREATE PROCEDURE shop.plans AS
SELECT p.id, p.customer, json_query(rest.get_plan(p.id)) AS [plan]
FROM shop.plan_request AS p
FOR JSON PATH;
