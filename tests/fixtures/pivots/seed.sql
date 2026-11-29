-- Seed for tests/fixtures/pivots. Invented data: a bicycle workshop's sales and builds. North sells in 2025 and 2026, south twice
-- in 2025, sales of no known region in 2025 and 2026, east only in 2024 and in an unknown year, so that every region but north lacks a
-- year a PIVOT lists, and a NULL region and a NULL year are both there. Each build has a part not yet counted (NULL), which an
-- UNPIVOT drops, and each paint and tape is missing from some build.
INSERT INTO tally.sale (sale_id, region, sold_in, amount, units, price, weight, sold_on)
VALUES (1, 'north', 2025, 10.50, 1, 1.00, 0.5, '2025-01-01'),
       (2, 'north', 2026, 20.00, 2, 2.00, 1.5, '2026-01-01'),
       (3, 'south', 2025, 5.00, 3, 3.00, 2.5, '2025-06-01'),
       (4, NULL, 2026, 7.00, 4, 4.00, 3.5, '2026-06-01'),
       (5, 'east', 2024, 1.00, 5, 5.00, 4.5, '2024-06-01'),
       (6, 'east', NULL, 2.00, 6, 6.00, 5.5, '2024-07-01'),
       (7, 'south', 2025, 6.00, 7, 7.00, 6.5, '2025-09-01'),
       (8, NULL, 2025, 3.00, 8, 8.00, 7.5, '2025-03-01');

INSERT INTO tally.build (build_id, wheels, frames, saddles, paint, tape)
VALUES (1, 2, 1, NULL, 'red', NULL),
       (2, NULL, 3, 1, NULL, 'black'),
       (3, 2, 1, 1, 'blue', 'white');
