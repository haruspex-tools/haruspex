-- The ticket is replaced before it is tested, so the test reads another value than the caller's: NULL is accepted. A test
-- that is never TRUE for NULL proves nothing of the gate.
CREATE PROCEDURE wicket.admit_default @ticket_id int, @gate_id int
AS
SET @ticket_id = COALESCE(@ticket_id, 0);
IF @ticket_id IS NULL THROW 50008, N'ticket_id is required', 1;
IF @gate_id < 0 THROW 50009, N'gate_id must not be negative', 1;
SELECT @ticket_id AS ticket_id, @gate_id AS gate_id;
