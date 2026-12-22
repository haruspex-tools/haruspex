-- The guesthouse fixture's seed: a guest with every column and one with none, stays in rooms named as an object's key is, and
-- preferences and notes with keys that no object lists.
INSERT INTO inn.guest (id, phone, prefs, notes) VALUES
    (1, N'555 0101', N'{"diet":"vegan","floor":2}', N'{"allergy":"nuts","phone":7}'),
    (2, NULL, N'{"floor":3}', N'["late arrival"]'),
    (3, NULL, NULL, NULL),
    (4, N'555 0104', N'{}', N'{}');
INSERT INTO inn.stay (guest_id, room, nights, comment) VALUES
    (1, '101', 2, N'Quiet'),
    (1, 'best', 1, NULL),
    (2, 'best', 4, NULL),
    (4, 'total', 3, N'Sea view');
