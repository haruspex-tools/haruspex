-- An OUTPUT parameter is never refused: its caller's value is read only if the body reads it. The ticket is.
CREATE PROCEDURE wicket.count_passages @ticket_id int, @passages int = NULL OUTPUT
AS
IF @ticket_id IS NULL THROW 50010, N'ticket_id is required', 1;
SELECT @passages = COUNT(*) FROM wicket.passage AS p WHERE p.ticket_id = @ticket_id;
