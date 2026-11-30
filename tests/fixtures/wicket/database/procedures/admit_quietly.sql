-- The CATCH swallows the guard's error, so a NULL ticket reaches the SELECT in a call that succeeds.
CREATE PROCEDURE wicket.admit_quietly @ticket_id int
AS
BEGIN TRY
    IF @ticket_id IS NULL THROW 50007, N'ticket_id is required', 1;
END TRY
BEGIN CATCH
END CATCH
SELECT @ticket_id AS ticket_id;
