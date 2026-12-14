-- Seed for tests/fixtures/routes. Invented stops and crossings chosen to reach what the paths allow: journeys of one, two and
-- three crossings; a stop whose kiosk and fare are NULL, reached last on one journey and passed through on another; crossings
-- with a toll and a note and without; and a stop no crossing leaves or reaches.
--
-- 1 Ashmoor -> 2 Brackwater -> 3 Cobble Quay -> 4 Dunmere, and 1 Ashmoor -> 5 Eelstone; 6 Fennick stands alone.
INSERT INTO transit.stop (stop_id, name, kiosk, fare)
VALUES (1, N'Ashmoor', N'North pier', 2.50),
       (2, N'Brackwater', NULL, NULL),
       (3, N'Cobble Quay', N'Harbour', 3.75),
       (4, N'Dunmere', N'Slipway', 1.20),
       (5, N'Eelstone', NULL, NULL),
       (6, N'Fennick', N'Lock', 4.00);

-- One statement a crossing: an edge's id is the order its row went in, and one statement's rows go in as its plan has them.
INSERT INTO transit.crossing ($from_id, $to_id, minutes, toll, note)
SELECT a.$node_id, b.$node_id, 12, NULL, NULL FROM transit.stop AS a, transit.stop AS b WHERE a.stop_id = 1 AND b.stop_id = 2;
INSERT INTO transit.crossing ($from_id, $to_id, minutes, toll, note)
SELECT a.$node_id, b.$node_id, 20, 1.50, 'tidal' FROM transit.stop AS a, transit.stop AS b WHERE a.stop_id = 2 AND b.stop_id = 3;
INSERT INTO transit.crossing ($from_id, $to_id, minutes, toll, note)
SELECT a.$node_id, b.$node_id, 9, NULL, NULL FROM transit.stop AS a, transit.stop AS b WHERE a.stop_id = 3 AND b.stop_id = 4;
INSERT INTO transit.crossing ($from_id, $to_id, minutes, toll, note)
SELECT a.$node_id, b.$node_id, 30, NULL, NULL FROM transit.stop AS a, transit.stop AS b WHERE a.stop_id = 1 AND b.stop_id = 5;
