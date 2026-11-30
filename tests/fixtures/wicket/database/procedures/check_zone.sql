-- Nested tests whose every NULL path ends in an error: THROW on one, RAISERROR of severity 16 and RETURN on the other. A
-- negative zone returns early, which says nothing of NULL.
CREATE PROCEDURE wicket.check_zone @zone int, @strict bit
AS
IF @zone IS NULL
BEGIN
    IF @strict = 1 THROW 50004, N'zone is required', 1;
    ELSE
    BEGIN
        RAISERROR(N'zone is required', 16, 1);
        RETURN;
    END
END
ELSE IF @zone < 0 RETURN;
SELECT t.ticket_id FROM wicket.ticket AS t WHERE t.zone = @zone;
