-- JSON_MODIFY over the declared columns (decision 0160), nested by FOR JSON: a key written with a value never NULL, always there;
-- one with a value that may be NULL, left out when null; append at a key the closed object doesn't have, which makes an array of
-- the value; a strict path to a required key; a stop appended to the route, of its own shape; and one write on another's result.
CREATE PROCEDURE parcels.modified_options
AS
SELECT p.parcel_id,
       json_modify(p.options, N'$.note', p.label) AS labelled,
       json_modify(p.options, N'$.attempts', CASE WHEN p.parcel_id > 2 THEN p.parcel_id END) AS attempted,
       json_modify(p.options, N'append $.tags', N'fragile') AS tagged,
       json_modify(p.options, N'strict $.speed', N'express') AS rushed,
       json_modify(p.route, N'append $', json_query(N'{"kind":"depot","depot":"East"}')) AS rerouted,
       json_modify(json_modify(p.options, N'$.signature', CAST(1 AS bit)), N'$.note', NULL) AS signed
FROM parcels.parcel AS p
ORDER BY p.parcel_id
FOR JSON PATH;
