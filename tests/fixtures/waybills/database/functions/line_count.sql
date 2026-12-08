-- Quiet: a function's parameter, whose reads run only as its callers call it.
CREATE FUNCTION ship.line_count(@lines nvarchar(max)) RETURNS int AS
BEGIN
    RETURN (SELECT COUNT(*) FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku'));
END;
