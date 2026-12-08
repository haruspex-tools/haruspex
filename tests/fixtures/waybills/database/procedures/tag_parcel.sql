-- A strict JSON_QUERY as a DECLARE's value: a scalar, or no key, fails the call; the declaration allows any value, or none.
CREATE PROCEDURE ship.tag_parcel @labels nvarchar(max) AS
DECLARE @tags nvarchar(max) = JSON_QUERY(@labels, 'strict $.tags');
SELECT @tags AS tags;
