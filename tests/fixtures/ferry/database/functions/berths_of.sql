CREATE FUNCTION ferry.berths_of (@call_sign varchar(10)) RETURNS int AS
BEGIN
    RETURN (SELECT v.berths FROM ferry.vessel AS v WHERE v.call_sign = @call_sign);
END;
