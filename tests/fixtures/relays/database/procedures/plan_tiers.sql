-- A path into the declared JSON: a tier of the schema's enum, nullable as a lax path and the call both may be.
CREATE PROCEDURE shop.plan_tiers AS
SELECT p.id, JSON_VALUE(rest.get_plan(p.id), '$.tier') AS tier, rest.get_plan(p.id) AS plan_text
FROM shop.plan_request AS p;
