-- RAISERROR fails the call but the procedure goes on, and writes the passage: NULL is accepted.
CREATE PROCEDURE wicket.warn_then_log @ticket_id int
AS
SET NOCOUNT ON;
IF @ticket_id IS NULL RAISERROR(N'ticket_id is required', 16, 1);
INSERT INTO wicket.passage (ticket_id, gate_id) VALUES (@ticket_id, NULL);
