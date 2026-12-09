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

INSERT INTO transit.crossing ($from_id, $to_id, minutes, toll, note)
SELECT a.$node_id, b.$node_id, v.minutes, v.toll, v.note
FROM (VALUES (1, 2, 12, NULL, NULL),
             (2, 3, 20, 1.50, 'tidal'),
             (3, 4, 9, NULL, NULL),
             (1, 5, 30, NULL, NULL)) AS v (from_stop, to_stop, minutes, toll, note)
JOIN transit.stop AS a ON a.stop_id = v.from_stop
JOIN transit.stop AS b ON b.stop_id = v.to_stop;
