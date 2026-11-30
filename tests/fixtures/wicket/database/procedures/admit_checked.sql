-- A guard inside TRY whose CATCH throws the error again still fails the call.
CREATE PROCEDURE wicket.admit_checked @ticket_id int
AS
BEGIN TRY
    IF @ticket_id IS NULL THROW 50005, N'ticket_id is required', 1;
END TRY
BEGIN CATCH
    THROW;
END CATCH
SELECT @ticket_id AS ticket_id;
