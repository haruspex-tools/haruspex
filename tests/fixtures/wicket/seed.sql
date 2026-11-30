-- Seed for tests/fixtures/wicket: two tickets, one without a holder.
INSERT INTO wicket.ticket (ticket_id, code, zone, holder)
VALUES (1, N'T-0001', 1, N'Ada'),
       (2, N'T-0002', 2, NULL);
