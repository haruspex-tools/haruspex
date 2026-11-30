-- The passage is written before the test, and a write stays when the call fails, so NULL is accepted.
CREATE PROCEDURE wicket.log_then_admit @ticket_id int
AS
SET NOCOUNT ON;
INSERT INTO wicket.passage (ticket_id, gate_id) VALUES (@ticket_id, NULL);
IF @ticket_id IS NULL THROW 50006, N'ticket_id is required', 1;
SELECT @ticket_id AS ticket_id;
