-- The common guard: a NULL ticket fails the call before anything else runs, so @ticket_id is required.
CREATE PROCEDURE wicket.admit @ticket_id int
AS
IF @ticket_id IS NULL THROW 50001, N'ticket_id is required', 1;
SELECT t.ticket_id, t.zone FROM wicket.ticket AS t WHERE t.ticket_id = @ticket_id;
