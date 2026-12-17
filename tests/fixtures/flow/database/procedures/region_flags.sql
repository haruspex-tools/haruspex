-- Compound bitwise operators: a tinyint of flags set for each region's code, a bit set from an int (any value not zero is 1),
-- a bigint toggled by each region's id, and the flags masked by a parameter that may be NULL.
CREATE PROCEDURE flow.region_flags
    @mask tinyint
AS
SET NOCOUNT ON;

DECLARE @seen tinyint = 0, @any bit = 0, @toggled bigint = 0;
SELECT @seen |= CASE r.code WHEN 'NTH' THEN 1 WHEN 'STH' THEN 2 WHEN 'EST' THEN 4 ELSE 8 END,
       @any |= r.region_id,
       @toggled ^= r.region_id
FROM flow.region AS r;

DECLARE @masked tinyint = @seen;
SET @masked &= @mask;

SELECT @seen AS seen, @any AS any_region, @toggled AS toggled, @masked AS masked;
