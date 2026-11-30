-- One test of two parameters joined by OR refuses each; the gate may be left out, and is refused all the same.
CREATE PROCEDURE wicket.admit_at @ticket_id int, @gate_id int = NULL
AS
SET NOCOUNT ON;
IF @ticket_id IS NULL OR @gate_id IS NULL
BEGIN
    THROW 50002, N'ticket_id and gate_id are required', 1;
END
INSERT INTO wicket.passage (ticket_id, gate_id) VALUES (@ticket_id, @gate_id);
SELECT @ticket_id AS ticket_id, @gate_id AS gate_id;
