-- A NULL ticket returns early with no error: the call succeeds, so NULL is accepted.
CREATE PROCEDURE wicket.peek @ticket_id int
AS
IF @ticket_id IS NULL RETURN;
SELECT t.zone FROM wicket.ticket AS t WHERE t.ticket_id = @ticket_id;
